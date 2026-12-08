using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

/// <summary>加班申请导入的计划。<see cref="Rejected"/> 为真时整份不写入；<see cref="DecisionsToDelete"/> 是申请时长变了、要作废的核对决定。</summary>
public class OvertimeImportPlan : ImportPlan<OvertimeRequest>
{
    public bool Rejected { get; set; }
    public List<OvertimeDecision> DecisionsToDelete { get; } = new();
}

/// <summary>加班申请明细导入：一人一天至多一张，同人同天已有的就地覆盖。
/// 文件里只要有一行认不出人、解析不了或同人同天重复，整份都不写入——少导几行会让那几个人的加班悄悄按 0 记。
/// 已封账周期里的行跳过，不算整份的问题。</summary>
public class OvertimeRequestImporter : DomainService
{
    private readonly IOvertimeRequestRepository _requests;
    private readonly IOvertimeDecisionRepository _decisions;
    private readonly IEmployeeRepository _employees;
    private readonly IClosedPeriodGuard _closedPeriods;

    public OvertimeRequestImporter(IOvertimeRequestRepository requests, IOvertimeDecisionRepository decisions, IEmployeeRepository employees, IClosedPeriodGuard closedPeriods)
    {
        _requests = requests; _decisions = decisions; _employees = employees; _closedPeriods = closedPeriods;
    }

    public virtual async Task<OvertimeImportPlan> PlanAsync(OvertimeParseResult parsed, Guid batchId)
    {
        var plan = new OvertimeImportPlan();
        foreach (var e in parsed.Errors) plan.Outcomes.Add(new ImportOutcome(e.RowNo, ImportAction.Failed, null, e.EmployeeExternalId, e.Message));
        if (parsed.Rows.Count == 0) { plan.Rejected = plan.Outcomes.Count > 0; return plan; }

        var byName = (await _employees.GetListByNamesAsync(parsed.Rows.Select(r => r.Name).Distinct().ToList())).ToLookup(e => e.Name);
        var resolved = new List<(OvertimeRow Row, Employee Employee)>();
        var seen = new HashSet<(Guid, DateOnly)>();
        foreach (var row in parsed.Rows)
        {
            var employee = Resolve(byName[row.Name].ToList(), row.Date, out var problem);
            if (employee == null) { Fail(plan, row, row.Name, problem!); continue; }
            if (!seen.Add((employee.Id, row.Date))) { Fail(plan, row, AccountOf(employee), $"{row.Date:yyyy-MM-dd} 在文件里出现了不止一行"); continue; }
            resolved.Add((row, employee));
        }
        if (plan.Outcomes.Any(o => o.Action == ImportAction.Failed))
        {
            plan.Rejected = true;
            plan.Outcomes.Add(new ImportOutcome(0, ImportAction.Warning, null, null, "文件里有行有问题，整份都没有导入；改好后重新上传"));
            return plan;
        }

        var (from, to) = (resolved.Min(x => x.Row.Date), resolved.Max(x => x.Row.Date));
        var employeeIds = resolved.Select(x => x.Employee.Id).Distinct().ToList();
        var closed = await _closedPeriods.GetClosedRangesAsync(from, to);
        var existing = (await _requests.GetListAsync(employeeIds, from, to)).ToDictionary(r => (r.EmployeeId, r.Date));
        var decisions = (await _decisions.GetListAsync(employeeIds, from, to)).ToDictionary(d => (d.EmployeeId, d.Date));

        foreach (var (row, employee) in resolved)
        {
            var account = AccountOf(employee);
            if (closed.FirstIntersecting(row.Date, row.Date) is { } hit)
            {
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, null, account, $"周期 {hit.Code} 已封账", ForceReport: true, SkipReason: ImportSkipReason.PeriodClosed));
                continue;
            }
            var key = (employee.Id, row.Date);
            var (position, output, remark) = (TextClip.Clip(row.Position, AttendanceConsts.MaxShortTextLength), TextClip.Clip(row.Output, AttendanceConsts.MaxRemarkLength), TextClip.Clip(row.Remark, AttendanceConsts.MaxRemarkLength));
            if (existing.TryGetValue(key, out var current))
            {
                var same = current.StatedMinutes == row.StatedMinutes && current.StartTime == row.Start && current.EndTime == row.End
                    && current.Position == position && current.Output == output && current.Remark == remark;
                if (same) { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, null, account, null)); continue; }
                var durationChanged = current.StatedMinutes != row.StatedMinutes;
                plan.Mutations.Add(() => current.SetDetails(row.Start, row.End, row.StatedMinutes, position, output, remark, batchId));
                plan.ToUpdate.Add(current);
                var voided = durationChanged && decisions.TryGetValue(key, out var decision);
                if (voided) plan.DecisionsToDelete.Add(decisions[key]);
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Updated, null, account, voided ? "申请时长变了，这一天要重新核对" : null, ForceReport: voided));
            }
            else
            {
                var request = new OvertimeRequest(GuidGenerator.Create(), CurrentTenant.Id, employee.Id, row.Date);
                request.SetDetails(row.Start, row.End, row.StatedMinutes, position, output, remark, batchId);
                plan.ToInsert.Add(request);
                plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Created, null, account, null));
            }
            plan.TrackDate(row.Date);
        }
        return plan;
    }

    public virtual async Task ApplyAsync(OvertimeImportPlan plan)
    {
        if (plan.Rejected) return;
        foreach (var mutate in plan.Mutations) mutate();
        if (plan.ToInsert.Count > 0) await _requests.InsertManyAsync(plan.ToInsert);
        if (plan.ToUpdate.Count > 0) await _requests.UpdateManyAsync(plan.ToUpdate);
        if (plan.DecisionsToDelete.Count > 0) await _decisions.DeleteManyAsync(plan.DecisionsToDelete);
    }

    /// <summary>按姓名认人：只有一个同名的就是他；有多个同名时取加班那天在职的，仍不唯一就认不出。</summary>
    private static Employee? Resolve(IReadOnlyList<Employee> sameName, DateOnly date, out string? problem)
    {
        problem = null;
        if (sameName.Count == 1) return sameName[0];
        if (sameName.Count == 0) { problem = "系统里没有这个姓名的员工"; return null; }
        var active = sameName.Where(e => e.IsActiveOn(date)).ToList();
        if (active.Count == 1) return active[0];
        problem = $"有 {sameName.Count} 个同名员工，{date:yyyy-MM-dd} 分不出是哪一个";
        return null;
    }

    private static string? AccountOf(Employee employee) => employee.FindExternalId(ExternalIdProvider.WeCom) ?? employee.Name;

    private static void Fail(OvertimeImportPlan plan, OvertimeRow row, string? who, string message)
        => plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, null, who, message));
}
