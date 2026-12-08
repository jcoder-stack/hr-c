using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Import;

public sealed class MakeupImportPlan : ImportPlan<MakeupRequest>
{
    public List<PunchRecord> PunchesToInsert { get; } = new();
    public List<Guid> PunchIdsToDelete { get; } = new();
}

/// <summary>补卡入库同时生成 Source=Makeup 打卡；同人同分钟已有打卡（企微已合并成正常(补卡)）则不生成。</summary>
public class MakeupImporter : ImportedRequestImporter<MakeupRow, MakeupRequest>
{
    private readonly IPunchRecordRepository _punches;
    private readonly Dictionary<Guid, HashSet<DateTime>> _occupiedMinutes = new();

    public MakeupImporter(IMakeupRequestRepository repository, IPunchRecordRepository punches) : base(repository)
    {
        _punches = punches;
    }

    protected override ImportPlan<MakeupRequest> NewPlan() => new MakeupImportPlan();

    protected override async Task PrepareAsync(ApprovalParseResult<MakeupRow> parsed, IReadOnlyDictionary<string, Guid> employeeIds, TimeZoneInfo tz, ImportPlan<MakeupRequest> plan)
    {
        _occupiedMinutes.Clear();
        foreach (var group in parsed.Rows.Where(r => employeeIds.ContainsKey(r.Account)).GroupBy(r => employeeIds[r.Account]))
        {
            var times = group.Select(r => WeComTimeParser.ToUtc(r.PunchLocal, tz)).ToList();
            _occupiedMinutes[group.Key] = await _punches.GetExistingMinutesAsync(group.Key, times.Min().AddDays(-1), times.Max().AddDays(1));
        }
    }

    protected override (DateOnly From, DateOnly To) RangeOf(MakeupRow row) => (row.Date, row.Date);

    protected override MakeupRequest NewEntity(Guid id, Guid employeeId, MakeupRow row, Guid batchId)
        => new(id, CurrentTenant.Id, employeeId, row.ExternalRecordId, batchId);

    protected override void Fill(MakeupRequest entity, MakeupRow row, TimeZoneInfo tz, ImportPlan<MakeupRequest> plan)
    {
        SetHead(entity, row.Head, tz);
        var punchUtc = WeComTimeParser.ToUtc(row.PunchLocal, tz);
        entity.SetDetails(row.Date, row.PunchType, row.SlotText, punchUtc);
        if (entity.Status != ImportedRequestStatus.Approved) return;   // 驳回 / 审批中的补卡只作为复核上下文，不生成打卡
        if (entity.CreatedPunchRecordId.HasValue) return;   // 再次导入且已生成过打卡，保留

        var minute = new DateTime(punchUtc.Year, punchUtc.Month, punchUtc.Day, punchUtc.Hour, punchUtc.Minute, 0, DateTimeKind.Utc);
        var occupied = _occupiedMinutes.TryGetValue(entity.EmployeeId, out var set) ? set : (_occupiedMinutes[entity.EmployeeId] = new HashSet<DateTime>());
        if (!occupied.Add(minute)) return;

        var remark = row.SlotText is { } slot ? $"补卡｜{slot}" : "补卡";
        var punch = new PunchRecord(GuidGenerator.Create(), CurrentTenant.Id, entity.EmployeeId, punchUtc, PunchSource.Makeup, PunchKind.Normal, row.ExternalRecordId, entity.ImportBatchId, remark);
        ((MakeupImportPlan)plan).PunchesToInsert.Add(punch);
        entity.LinkPunch(punch.Id);
    }

    protected override bool SameContent(MakeupRequest current, MakeupRow row, TimeZoneInfo tz)
        => current.PunchTimeUtc == WeComTimeParser.ToUtc(row.PunchLocal, tz);

    protected override void OnRevoke(MakeupRequest entity, ImportPlan<MakeupRequest> plan)
    {
        if (!entity.CreatedPunchRecordId.HasValue) return;
        ((MakeupImportPlan)plan).PunchIdsToDelete.Add(entity.CreatedPunchRecordId.Value);
        entity.LinkPunch(null);
    }

    protected override async Task ApplyExtrasAsync(ImportPlan<MakeupRequest> plan)
    {
        var p = (MakeupImportPlan)plan;
        if (p.PunchesToInsert.Count > 0) await _punches.InsertManyAsync(p.PunchesToInsert);
        if (p.PunchIdsToDelete.Count > 0) await _punches.DeleteByIdsAsync(p.PunchIdsToDelete);
    }
}
