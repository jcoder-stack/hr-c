using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

/// <summary>排班表导入的计划；只新增不更新，回滚即删除本批两类行。ToInsert 即 <see cref="AssignmentsToInsert"/>。</summary>
public class ScheduleImportPlan : ImportPlan<EmployeeAssignment>
{
    public List<EmployeeAssignment> AssignmentsToInsert => ToInsert;
    public List<ScheduleOverride> OverridesToInsert { get; } = new();
    public HashSet<Guid> AffectedEmployeeIds { get; } = new();
}

/// <summary>排班表导入：一行一个人一段日期，考勤组行落成手工分配，班次行落成逐日排班覆盖。</summary>
public class ScheduleImporter : DomainService
{
    private readonly IEmployeeRepository _employees;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IShiftRepository _shifts;
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IScheduleOverrideRepository _overrides;
    private readonly IClosedPeriodGuard _closedPeriods;
    private readonly ScheduleSwapChecker _swapChecker;
    private readonly ScheduleManager _scheduleManager;

    public ScheduleImporter(IEmployeeRepository employees, IAttendanceGroupRepository groups, IShiftRepository shifts,
        IEmployeeAssignmentRepository assignments, IScheduleOverrideRepository overrides, IClosedPeriodGuard closedPeriods,
        ScheduleSwapChecker swapChecker, ScheduleManager scheduleManager)
    {
        _employees = employees; _groups = groups; _shifts = shifts;
        _assignments = assignments; _overrides = overrides; _closedPeriods = closedPeriods;
        _swapChecker = swapChecker; _scheduleManager = scheduleManager;
    }

    public virtual async Task<ScheduleImportPlan> PlanAsync(ScheduleParseResult parsed, Guid batchId)
    {
        var plan = new ScheduleImportPlan();
        foreach (var e in parsed.Errors) plan.Outcomes.Add(new ImportOutcome(e.RowNo, ImportAction.Failed, null, e.EmployeeExternalId, e.Message));
        if (parsed.Rows.Count == 0) return plan;

        var (employeeIdsByAccount, employeesById) = await LoadEmployeesAsync(parsed);
        var groupsByText = Index(await _groups.GetActiveListAsync(), g => g.Code, g => g.Name);
        var shiftsByText = Index(await _shifts.GetListAsync(), s => s.Code, s => s.Name);

        var swapDates = parsed.Rows.Where(r => r.SwapRestDate.HasValue).Select(r => r.SwapRestDate!.Value).ToList();
        var rangeFrom = parsed.Rows.Select(r => r.From).Concat(swapDates).Min();
        var rangeTo = parsed.Rows.Select(r => r.To).Concat(swapDates).Max();
        var employeeIds = employeeIdsByAccount.Values.Distinct().ToList();
        var closed = await _closedPeriods.GetClosedRangesAsync(rangeFrom, rangeTo);
        var existingAssignments = employeeIds.Count == 0
            ? new List<EmployeeAssignment>()
            : (await _assignments.GetListByEmployeesInRangeAsync(employeeIds, rangeFrom, rangeTo)).Where(a => a.Source == AssignmentSource.Manual).ToList();
        var existingOverrideDays = employeeIds.Count == 0
            ? new HashSet<(Guid, DateOnly)>()
            : (await _overrides.GetListInRangeAsync(employeeIds, rangeFrom, rangeTo))
                .Where(o => o.Scope == ScheduleOverrideScope.Employee).Select(o => (o.TargetId, o.Date)).ToHashSet();

        var plannedAssignments = new List<(Guid EmployeeId, DateOnly From, DateOnly To)>();
        var plannedOverrideDays = new HashSet<(Guid, DateOnly)>();

        foreach (var row in parsed.Rows)
        {
            var hasGroup = !string.IsNullOrWhiteSpace(row.GroupText);
            var hasShift = !string.IsNullOrWhiteSpace(row.ShiftText);
            if (hasGroup == hasShift)
            { Fail(plan, row, $"「{ScheduleTemplateFormat.ColGroup}」与「{ScheduleTemplateFormat.ColShift}」必须且只能填一个"); continue; }

            var days = row.To.DayNumber - row.From.DayNumber + 1;
            if (hasGroup && row.SwapRestDate.HasValue)
            { Fail(plan, row, $"「{ScheduleTemplateFormat.ColSwapRest}」只能配合「{ScheduleTemplateFormat.ColShift}」使用"); continue; }

            if (days > AttendanceConsts.MaxScheduleImportRowDays)
            { Fail(plan, row, $"单行最多 {AttendanceConsts.MaxScheduleImportRowDays} 天，长期归属请用员工分配 / 分配规则"); continue; }

            if (!employeeIdsByAccount.TryGetValue(row.Account, out var employeeId))
            { Fail(plan, row, "账号未建档"); continue; }

            var fullyClosed = closed.Contains(row.From, row.To);
            if (fullyClosed != null)
            { plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Skipped, null, row.Account, $"周期 {fullyClosed.Code} 已封账", ForceReport: true, SkipReason: ImportSkipReason.PeriodClosed)); continue; }
            var touched = closed.Intersecting(row.From, row.To).Select(r => r.Code).ToList();
            var closedNote = touched.Count > 0 ? $"周期 {string.Join("、", touched)} 已封账，该部分不重算" : null;

            if (hasGroup)
            {
                if (!groupsByText.TryGetValue(Key(row.GroupText), out var group))
                { Fail(plan, row, $"考勤组「{row.GroupText}」不存在或已停用"); continue; }

                var clash = existingAssignments.FirstOrDefault(a => a.EmployeeId == employeeId && a.Overlaps(row.From, row.To));
                if (clash != null)
                { Fail(plan, row, $"与现有手工分配 {clash.EffectiveDate:yyyy-MM-dd}~{Show(clash.ExpiryDate)} 重叠，请先在员工分配页处理或回滚上一批"); continue; }
                if (plannedAssignments.Any(p => p.EmployeeId == employeeId && p.From <= row.To && p.To >= row.From))
                { Fail(plan, row, "与同一文件内前一行的考勤组区间重叠"); continue; }

                plan.AssignmentsToInsert.Add(new EmployeeAssignment(GuidGenerator.Create(), CurrentTenant.Id, employeeId, group.Id,
                    row.From, row.To, AssignmentSource.Manual, ruleId: null, anchorDate: null, importBatchId: batchId));
                plannedAssignments.Add((employeeId, row.From, row.To));
            }
            else
            {
                var shiftKey = Key(row.ShiftText);
                var rest = shiftKey == ScheduleTemplateFormat.RestDayText;
                var followGroup = shiftKey == ScheduleTemplateFormat.WorkdayText;
                Shift? shift = null;
                if (!rest && !followGroup && !shiftsByText.TryGetValue(shiftKey, out shift))
                { Fail(plan, row, $"班次「{row.ShiftText}」不存在"); continue; }

                if (row.SwapRestDate is { } swapRest)
                {
                    var problem = await CheckSwapAsync(row, rest, days, swapRest, employeesById[employeeId], closed);
                    if (problem != null) { Fail(plan, row, problem); continue; }
                }

                var dates = Enumerable.Range(0, days).Select(i => row.From.AddDays(i)).ToList();
                var written = row.SwapRestDate is { } swap ? dates.Append(swap).ToList() : dates;
                var taken = written.Count(d => existingOverrideDays.Contains((employeeId, d)) || plannedOverrideDays.Contains((employeeId, d)));
                if (taken > 0) { Fail(plan, row, $"{taken} 天已有排班覆盖"); continue; }
                if (plan.OverridesToInsert.Count + written.Count > AttendanceConsts.MaxScheduleImportOverrideDays)
                { Fail(plan, row, $"整批排班覆盖超过 {AttendanceConsts.MaxScheduleImportOverrideDays} 天上限，请分批导入"); continue; }

                if (followGroup)
                {
                    // 随考勤组取不出上班班次的日子（循环排班的组）写进去也排不上，与其静默跳过不如整行失败
                    var unresolved = (await _scheduleManager.PreviewOverridesAsync(ScheduleOverrideScope.Employee, new[] { employeeId },
                        row.From, row.To, ScheduleOverrideKind.ScheduledWorkday, null)).Count(d => d.Unresolved);
                    if (unresolved > 0)
                    { Fail(plan, row, $"{unresolved} 天按考勤组取不出上班班次（循环排班的组），请在「{ScheduleTemplateFormat.ColShift}」填具体班次"); continue; }
                }

                foreach (var date in dates)
                {
                    plan.OverridesToInsert.Add(new ScheduleOverride(GuidGenerator.Create(), CurrentTenant.Id, ScheduleOverrideScope.Employee, employeeId, date,
                        rest ? ScheduleOverrideKind.RestDay : ScheduleOverrideKind.ScheduledWorkday, shift?.Id, row.Remark, batchId));
                    plannedOverrideDays.Add((employeeId, date));
                }
                if (row.SwapRestDate is { } restDate)
                {
                    plan.OverridesToInsert.Add(new ScheduleOverride(GuidGenerator.Create(), CurrentTenant.Id, ScheduleOverrideScope.Employee, employeeId, restDate,
                        ScheduleOverrideKind.RestDay, null, row.Remark, batchId));
                    plannedOverrideDays.Add((employeeId, restDate));
                    plan.TrackDate(restDate);
                }
            }

            plan.AffectedEmployeeIds.Add(employeeId);
            plan.TrackDate(row.From); plan.TrackDate(row.To);
            plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Created, null, row.Account, closedNote, ForceReport: closedNote != null));
        }

        return plan;
    }

    public virtual async Task ApplyAsync(ScheduleImportPlan plan)
    {
        if (plan.AssignmentsToInsert.Count > 0) await _assignments.InsertManyAsync(plan.AssignmentsToInsert);
        if (plan.OverridesToInsert.Count > 0) await _overrides.InsertManyAsync(plan.OverridesToInsert);
    }

    private async Task<(Dictionary<string, Guid> IdsByAccount, Dictionary<Guid, Employee> ById)> LoadEmployeesAsync(ScheduleParseResult parsed)
    {
        var accounts = parsed.Rows.Select(r => r.Account).Distinct().ToList();
        var map = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var byId = new Dictionary<Guid, Employee>();
        foreach (var employee in await _employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, accounts))
        {
            byId[employee.Id] = employee;
            foreach (var ext in employee.ExternalIds.Where(x => x.Provider == ExternalIdProvider.WeCom))
                map[ext.Value] = employee.Id;
        }
        return (map, byId);
    }

    /// <summary>调班行（填了对调休息日）的额外条件，口径与接口调班一致；返回失败原因，可写入时为 null。</summary>
    private async Task<string?> CheckSwapAsync(ScheduleRow row, bool rest, int days, DateOnly swapRest, Employee employee, IReadOnlyList<ClosedRange> closed)
    {
        if (rest) return $"填了「{ScheduleTemplateFormat.ColSwapRest}」时「{ScheduleTemplateFormat.ColShift}」要填「{ScheduleTemplateFormat.WorkdayText}」或具体班次";
        if (days != 1) return $"填了「{ScheduleTemplateFormat.ColSwapRest}」时一行只写一天（{ScheduleTemplateFormat.ColFrom}与{ScheduleTemplateFormat.ColTo}相同）";
        if (closed.Contains(swapRest, swapRest) is { } hit) return $"{ScheduleTemplateFormat.ColSwapRest} {swapRest:yyyy-MM-dd} 所在周期 {hit.Code} 已封账";
        var check = await _swapChecker.CheckAsync(employee, row.From, swapRest);
        return check.Problem switch
        {
            ScheduleSwapProblem.None => null,
            ScheduleSwapProblem.SameDay => $"「{ScheduleTemplateFormat.ColSwapRest}」与上班日是同一天",
            ScheduleSwapProblem.NotEmployed => $"{check.Date:yyyy-MM-dd} 不在职，不能调班",
            _ => $"调班要一天原本上班、一天原本不上班，{check.Date:yyyy-MM-dd} 不符合"
        };
    }

    /// <summary>编码与名称同索引；编码先进，重名的后者不覆盖前者。</summary>
    private static Dictionary<string, T> Index<T>(IReadOnlyCollection<T> items, Func<T, string> code, Func<T, string> name)
    {
        var map = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items) map.TryAdd(code(item).Trim(), item);
        foreach (var item in items) map.TryAdd(name(item).Trim(), item);
        return map;
    }

    private static void Fail(ScheduleImportPlan plan, ScheduleRow row, string message)
        => plan.Outcomes.Add(new ImportOutcome(row.RowNo, ImportAction.Failed, null, row.Account, message));

    private static string Key(string? text) => text!.Trim();
    private static string Show(DateOnly? date) => date?.ToString("yyyy-MM-dd") ?? "无止期";
}
