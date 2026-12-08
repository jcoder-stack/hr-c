using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>加班机刷卡表导入：一份文件一个批次，只新增系统里还没有的卡，不写打卡记录，不碰任何核算数据。</summary>
public class OvertimeMachineImporter : ITransientDependency
{
    private readonly IImportBatchRepository _batches;
    private readonly ImportBatchManager _manager;
    private readonly ImportFailureRecorder _failures;
    private readonly OvertimeMachineWorkbookReader _reader;
    private readonly IOvertimeMachinePersonRepository _people;
    private readonly IOvertimeMachinePunchRepository _punches;
    private readonly IEmployeeRepository _employees;
    private readonly IGuidGenerator _guids;
    private readonly ICurrentTenant _tenant;

    public OvertimeMachineImporter(IImportBatchRepository batches, ImportBatchManager manager, ImportFailureRecorder failures, OvertimeMachineWorkbookReader reader,
        IOvertimeMachinePersonRepository people, IOvertimeMachinePunchRepository punches, IEmployeeRepository employees, IGuidGenerator guids, ICurrentTenant tenant)
    {
        _batches = batches; _manager = manager; _failures = failures; _reader = reader;
        _people = people; _punches = punches; _employees = employees; _guids = guids; _tenant = tenant;
    }

    /// <param name="batchId">批量导入事先记下的批次 Id：重试时按它判断这份导过没有；不传则新生成。</param>
    public virtual async Task<ImportBatch> ImportAsync(string fileName, byte[] content, bool dryRun, Guid? batchId = null)
    {
        OvertimeMachineSheet sheet;
        try { sheet = OvertimeMachineSheetParser.Parse(_reader.Read(new MemoryStream(content, writable: false))); }
        catch (BusinessException e) when (e.Code == AttendanceErrorCodes.OvertimeMachineSheetInvalid)
        {
            return await _failures.RecordAsync(ImportKind.OvertimeMachine, fileName, dryRun, e.Data["Reason"]?.ToString() ?? "读不出弹性时长刷卡表", batchId);
        }
        if (UnusableIdentity(sheet) is { } problem) return await _failures.RecordAsync(ImportKind.OvertimeMachine, fileName, dryRun, problem, batchId);

        var batch = _manager.Create(ImportKind.OvertimeMachine, fileName, dryRun, batchId);
        var byIdentity = sheet.Cards.GroupBy(c => (c.MachineNo, c.MachineName)).ToList();
        var known = (await _people.GetListAsync(assigned: null)).ToDictionary(p => (p.MachineNo, p.MachineName));
        var existing = (await _punches.GetListAsync(byIdentity.Where(g => known.ContainsKey(g.Key)).Select(g => known[g.Key].Id).ToList(), sheet.From, sheet.To))
            .Select(p => (p.PersonId, p.Date, p.MinuteOfDay)).ToHashSet();
        var employees = (await _employees.GetListByNamesAsync(byIdentity.Select(g => g.Key.MachineName).Distinct().ToList())).ToLookup(e => e.Name);

        var newPeople = new List<OvertimeMachinePerson>();
        var autoAssigned = new List<OvertimeMachinePerson>();
        var newPunches = new List<OvertimeMachinePunch>();
        var unmatched = new List<(string MachineNo, string MachineName)>();
        var (alreadyStored, repeated) = (0, 0);
        foreach (var group in byIdentity)
        {
            var isKnown = known.TryGetValue(group.Key, out var person);
            if (!isKnown)
            {
                person = new OvertimeMachinePerson(_guids.Create(), _tenant.Id, group.Key.MachineNo, group.Key.MachineName);
                newPeople.Add(person);
            }
            var assignee = person!.FindAutoAssignee(employees[group.Key.MachineName]);
            // 试运行不改已保存的人：实体受跟踪，改了会随工作单元落库
            if (assignee != null && !dryRun)
            {
                person.AssignEmployee(assignee);
                if (isKnown) autoAssigned.Add(person);
            }
            if (person.EmployeeId == null && assignee == null) unmatched.Add(group.Key);

            var seen = new HashSet<(DateOnly, int)>();
            foreach (var card in group)
            {
                if (!seen.Add((card.Date, card.MinuteOfDay))) repeated++;
                else if (existing.Contains((person.Id, card.Date, card.MinuteOfDay))) alreadyStored++;
                else newPunches.Add(new OvertimeMachinePunch(_guids.Create(), _tenant.Id, person.Id, card.Date, card.MinuteOfDay, batch.Id));
            }
        }

        batch.AddRow(_guids.Create(), 0, ImportRowOutcome.Warning, null, null,
            $"{sheet.From:yyyy-MM-dd} 至 {sheet.To:yyyy-MM-dd}，有刷卡的 {byIdentity.Count} 人，其中待对应员工 {unmatched.Count} 人");
        var rowNo = 0;
        foreach (var (no, name) in unmatched)
            batch.AddRow(_guids.Create(), ++rowNo, ImportRowOutcome.Warning, null, null, $"「{name}」（工号 {no}）没有对应到员工，卡照常保存，对应后才统计");
        if (alreadyStored > 0) batch.AddSkip(_guids.Create(), ImportSkipReason.NoChange, alreadyStored);
        if (repeated > 0) batch.AddSkip(_guids.Create(), ImportSkipReason.DuplicateMinute, repeated);
        batch.Complete(total: sheet.Cards.Count, created: newPunches.Count, updated: 0, revoked: 0, skipped: alreadyStored + repeated, failed: 0, sheet.From, sheet.To);
        await _batches.InsertAsync(batch, autoSave: true);

        if (!dryRun)
        {
            await _people.InsertManyAsync(newPeople, autoSave: true);
            await _people.UpdateManyAsync(autoAssigned, autoSave: true);
            await _punches.InsertManyAsync(newPunches, autoSave: true);
        }
        return batch;
    }

    /// <summary>工号为空、工号或姓名超长的人存不下，整份拒绝。</summary>
    private static string? UnusableIdentity(OvertimeMachineSheet sheet)
    {
        foreach (var card in sheet.Cards)
        {
            if (string.IsNullOrWhiteSpace(card.MachineNo)) return $"「{card.MachineName}」有刷卡但没有工号";
            if (card.MachineNo.Length > AttendanceConsts.MaxCodeLength) return $"工号超过 {AttendanceConsts.MaxCodeLength} 个字";
            if (card.MachineName.Length > AttendanceConsts.MaxNameLength) return $"工号 {card.MachineNo} 的姓名超过 {AttendanceConsts.MaxNameLength} 个字";
        }
        return null;
    }
}
