using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Calculation;

[Authorize(AttendancePermissions.Calculation.Default)]
public class IssueAppService : AttendanceAppService, IIssueAppService
{
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly MakeupCutoffCalendar _cutoffs;
    private readonly EmployeeGroupNameResolver _groupNames;
    private readonly IssueQueryFactory _queries;
    private readonly OffSchedulePendingCounter _offSchedule;
    private readonly IAttendancePeriodRepository _periods;
    private readonly WeComNoRecordFinder _noRecords;

    public IssueAppService(IAttendanceDayRepository days, IEmployeeDayScheduleRepository schedules, IAttendanceGroupRepository groups, IEmployeeRepository employees, IDepartmentRepository departments,
        MakeupCutoffCalendar cutoffs, EmployeeGroupNameResolver groupNames, IssueQueryFactory queries, OffSchedulePendingCounter offSchedule,
        IAttendancePeriodRepository periods, WeComNoRecordFinder noRecords)
    {
        _days = days; _schedules = schedules; _groups = groups; _employees = employees; _departments = departments; _cutoffs = cutoffs; _groupNames = groupNames; _queries = queries; _offSchedule = offSchedule; _periods = periods; _noRecords = noRecords;
    }

    /// <summary>
    /// 异常状态按「排班窗口结束 + 组补卡时限」与当前时间比较现算。
    /// 状态依赖排班窗口与考勤组时限，SQL 里算不出，所以带 Status 过滤时必须先全量取回再现算、过滤、分页，
    /// 否则计数与页码都是错的；调用方按结算周期查询，一个月一千行量级，全量取回可以接受；区间上限复用重算的天数配置。
    /// </summary>
    public virtual async Task<PagedResultDto<IssueDto>> GetListAsync(GetIssueListInput input)
    {
        CheckRange(input.From, input.To);

        var query = await _queries.CreateAsync(input.From, input.To, IssueQueryFactory.Merge(input.DepartmentId, input.DepartmentIds), input.IncludeSubDepartments, input.EmployeeId, IssueQueryFactory.Merge(input.AttendanceGroupId, input.AttendanceGroupIds), input.IssueTypes, input.Filter);

        if (input.Status.HasValue)
        {
            var allDays = await _days.GetIssuesAsync(query, input.Reviewed, input.Sorting, 0, int.MaxValue);
            var matched = (await ToIssuesAsync(allDays)).Where(i => i.Status == input.Status.Value).ToList();
            return new PagedResultDto<IssueDto>(matched.Count, matched.Skip(input.SkipCount).Take(input.MaxResultCount).ToList());
        }

        var total = await _days.GetIssueCountAsync(query, input.Reviewed);
        var days = await _days.GetIssuesAsync(query, input.Reviewed, input.Sorting, input.SkipCount, input.MaxResultCount);
        return new PagedResultDto<IssueDto>(total, await ToIssuesAsync(days));
    }

    public virtual async Task<PagedResultDto<EmployeeIssueSummaryDto>> GetByEmployeeAsync(GetEmployeeIssueListInput input)
    {
        CheckRange(input.From, input.To);

        var query = await _queries.CreateAsync(input.From, input.To, IssueQueryFactory.Merge(input.DepartmentId, input.DepartmentIds), input.IncludeSubDepartments, null, IssueQueryFactory.Merge(input.AttendanceGroupId, input.AttendanceGroupIds), input.IssueTypes, input.Filter);
        var offSchedule = (input.IncludeOffSchedule || input.OffScheduleOnly) && await AuthorizationService.IsGrantedAsync(AttendancePermissions.Punches.Default)
            ? await _offSchedule.CountAsync(input.From, input.To, query.EmployeeIds, query.AttendanceGroupIds)
            : null;

        if (input.OffScheduleOnly)
        {
            if (offSchedule == null) return new PagedResultDto<EmployeeIssueSummaryDto>(0, new List<EmployeeIssueSummaryDto>());
            var ordered = await OrderByPendingAsync(offSchedule, offSchedule.Keys);
            var pageIds = ordered.Skip(input.SkipCount).Take(input.MaxResultCount).ToList();
            var page = await SummariesOfAsync(query, pageIds);
            return new PagedResultDto<EmployeeIssueSummaryDto>(ordered.Count,
                await ToEmployeeRowsAsync(input, page, await _groupNames.ResolveAsync(pageIds, input.From, input.To), offSchedule));
        }

        long count;
        List<EmployeeIssueSummary> summaries;
        Dictionary<Guid, string?> groupNames;
        if (TryReadGroupSorting(input.Sorting, out var descending))
        {
            (count, summaries, groupNames) = await PageByGroupNameAsync(query, input, descending);
        }
        else
        {
            count = await _days.GetIssueEmployeeCountAsync(query, input.Reviewed);
            summaries = await _days.GetIssueSummariesAsync(query, input.Reviewed, input.Sorting, input.SkipCount, input.MaxResultCount);
            // 组名要按整段覆盖天数解析，代价不小；只显示时解析当前这一页
            groupNames = await _groupNames.ResolveAsync(summaries.Select(s => s.EmployeeId).ToList(), input.From, input.To);
        }

        // 只有排班异常的人不参与核算异常的排序，固定排在命中集合之后，翻页时接着往下数
        if (offSchedule is { Count: > 0 } && query.IssueTypes == null && input.Reviewed != true)
        {
            var hit = (await _days.GetIssueEmployeeIdsAsync(query, input.Reviewed)).ToHashSet();
            var extras = await OrderByPendingAsync(offSchedule, offSchedule.Keys.Where(id => !hit.Contains(id)));
            var extraIds = extras.Skip((int)Math.Max(0, input.SkipCount - count)).Take(input.MaxResultCount - summaries.Count).ToList();
            if (extraIds.Count > 0)
            {
                summaries = summaries.Concat(await SummariesOfAsync(query, extraIds)).ToList();
                foreach (var (id, name) in await _groupNames.ResolveAsync(extraIds, input.From, input.To)) groupNames[id] = name;
            }
            count += extras.Count;
        }

        return new PagedResultDto<EmployeeIssueSummaryDto>(count, await ToEmployeeRowsAsync(input, summaries, groupNames, offSchedule));
    }

    /// <summary>待处理天数多的在前，同数按姓名。</summary>
    private async Task<List<Guid>> OrderByPendingAsync(IReadOnlyDictionary<Guid, int> pending, IEnumerable<Guid> ids)
    {
        var list = ids.ToList();
        if (list.Count == 0) return list;
        var names = (await _employees.GetListByIdsAsync(list)).ToDictionary(e => e.Id, e => e.Name);
        return list.OrderByDescending(id => pending.GetValueOrDefault(id))
            .ThenBy(id => names.GetValueOrDefault(id) ?? string.Empty, StringComparer.Ordinal).ThenBy(id => id).ToList();
    }

    /// <summary>这几个人在区间内的核算异常汇总（不按类型与复核筛），按给定顺序；没有异常日的人补一行零。</summary>
    private async Task<List<EmployeeIssueSummary>> SummariesOfAsync(IssueQuery query, List<Guid> ids)
    {
        if (ids.Count == 0) return new List<EmployeeIssueSummary>();
        var found = (await _days.GetIssueSummariesAsync(query with { EmployeeIds = ids, IssueTypes = null }, null, null, 0, ids.Count)).ToDictionary(s => s.EmployeeId);
        return ids.Select(id => found.GetValueOrDefault(id) ?? new EmployeeIssueSummary(id, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)).ToList();
    }

    private async Task<List<EmployeeIssueSummaryDto>> ToEmployeeRowsAsync(GetEmployeeIssueListInput input, List<EmployeeIssueSummary> summaries, Dictionary<Guid, string?> groupNames, IReadOnlyDictionary<Guid, int>? offSchedule)
    {
        var employees = (await _employees.GetListByIdsAsync(summaries.Select(s => s.EmployeeId).ToList(), includeDetails: true)).ToDictionary(e => e.Id);
        // 显示是这个人全部部门拼接的文本；库里按部门排序时只能用第一个部门的名字当排序键，两者不是一回事，互不冲突
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var noRecords = input.IncludeWeComNoRecord ? await CountNoRecordDaysAsync(input, summaries.Select(s => s.EmployeeId).ToList()) : null;
        return summaries.Select(s =>
        {
            var employee = employees.GetValueOrDefault(s.EmployeeId);
            return new EmployeeIssueSummaryDto
            {
                EmployeeId = s.EmployeeId, EmployeeNo = employee?.EmployeeNo, EmployeeName = employee?.Name ?? string.Empty, WeComAccount = employee?.FindExternalId(ExternalIdProvider.WeCom),
                DepartmentName = employee != null ? DepartmentPathText.Join(employee, departments) : null,
                AttendanceGroupName = groupNames.GetValueOrDefault(s.EmployeeId),
                IssueDays = s.IssueDays, ReviewedDays = s.ReviewedDays, ConfirmedDays = s.ConfirmedDays, UnreviewedDays = s.UnreviewedDays,
                AbsentDays = s.AbsentDays, LateDays = s.LateDays, EarlyLeaveDays = s.EarlyLeaveDays,
                MissingCheckInDays = s.MissingCheckInDays, MissingCheckOutDays = s.MissingCheckOutDays, ShiftMismatchDays = s.ShiftMismatchDays,
                AbsentMinutes = s.AbsentMinutes, LateMinutes = s.LateMinutes, EarlyLeaveMinutes = s.EarlyLeaveMinutes,
                OffSchedulePendingDays = offSchedule?.GetValueOrDefault(s.EmployeeId) ?? 0,
                WeComNoRecordDays = noRecords?.GetValueOrDefault(s.EmployeeId) ?? 0
            };
        }).ToList();
    }

    private async Task<Dictionary<Guid, int>> CountNoRecordDaysAsync(GetEmployeeIssueListInput input, List<Guid> employeeIds)
    {
        var period = await _periods.GetContainingAsync(input.From);
        if (period == null) return new Dictionary<Guid, int>();
        return (await _noRecords.FindAsync(period, employeeIds)).PendingDays
            .Where(d => input.From <= d.Date && d.Date <= input.To)
            .GroupBy(d => d.EmployeeId).ToDictionary(g => g.Key, g => g.Count());
    }

    /// <summary>
    /// 按组名排序只能在内存里做：组名是「区间内覆盖天数最多的组」，数据库里排不出来。
    /// 因此先把整个命中集合解析一遍再分页——先分页后排序会让第二页的顺序对不上。
    /// 命中集合是「区间内有异常的人」，几十到几百的量级，一次内存排序远比把相关子查询钉进列表主查询划算。
    /// </summary>
    private async Task<(long Count, List<EmployeeIssueSummary> Summaries, Dictionary<Guid, string?> GroupNames)> PageByGroupNameAsync(
        IssueQuery query, GetEmployeeIssueListInput input, bool descending)
    {
        var allIds = await _days.GetIssueEmployeeIdsAsync(query, input.Reviewed);
        var groupNames = await _groupNames.ResolveAsync(allIds, input.From, input.To);
        // 没有分配的人组名为 null，按 "" 排序让它固定落在同一端，升序降序的相对位置一致
        var ordered = descending
            ? allIds.OrderByDescending(id => groupNames.GetValueOrDefault(id) ?? string.Empty, StringComparer.Ordinal).ThenBy(id => id)
            : allIds.OrderBy(id => groupNames.GetValueOrDefault(id) ?? string.Empty, StringComparer.Ordinal).ThenBy(id => id);
        var pageIds = ordered.Skip(input.SkipCount).Take(input.MaxResultCount).ToList();
        if (pageIds.Count == 0) return (allIds.Count, new List<EmployeeIssueSummary>(), groupNames);

        var page = await _days.GetIssueSummariesAsync(query with { EmployeeIds = pageIds }, input.Reviewed, null, 0, pageIds.Count);
        var byId = page.ToDictionary(s => s.EmployeeId);
        return (allIds.Count, pageIds.Where(byId.ContainsKey).Select(id => byId[id]).ToList(), groupNames);
    }

    /// <summary>组名排序不在仓储白名单里，先在这里认出来。</summary>
    private static bool TryReadGroupSorting(string? sorting, out bool descending)
    {
        descending = false;
        if (string.IsNullOrWhiteSpace(sorting)) return false;
        var parts = sorting.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!parts[0].Equals(nameof(EmployeeIssueSummaryDto.AttendanceGroupName), StringComparison.OrdinalIgnoreCase)) return false;
        descending = parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
        return true;
    }

    private static void CheckRange(DateOnly from, DateOnly to)
    {
        if (to < from || to.DayNumber - from.DayNumber + 1 > AttendanceConsts.MaxRecalculationDays)
            throw new BusinessException(AttendanceErrorCodes.IssueQueryRangeTooLarge).WithData("Days", AttendanceConsts.MaxRecalculationDays);
    }

    private async Task<List<IssueDto>> ToIssuesAsync(IReadOnlyList<IssueDayRow> rows)
    {
        if (rows.Count == 0) return new List<IssueDto>();

        var days = rows.Select(r => r.Day).ToList();
        var dayEmployeeIds = days.Select(d => d.EmployeeId).Distinct().ToList();
        var schedules = (await _schedules.GetListByEmployeesAsync(dayEmployeeIds, days.Min(d => d.Date), days.Max(d => d.Date))).ToDictionary(s => (s.EmployeeId, s.Date));
        var groups = (await _groups.GetListByIdsAsync(days.Where(d => d.AttendanceGroupId.HasValue).Select(d => d.AttendanceGroupId!.Value).Distinct().ToList())).ToDictionary(g => g.Id);
        var employees = (await _employees.GetListByIdsAsync(dayEmployeeIds, includeDetails: true)).ToDictionary(e => e.Id);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var now = Clock.Now;
        var cutoffs = await _cutoffs.BuildAsync(days.Min(d => d.Date), days.Max(d => d.Date));

        var items = new List<IssueDto>();
        foreach (var row in rows)
        {
            var d = row.Day;
            var schedule = schedules.GetValueOrDefault((d.EmployeeId, d.Date));
            var group = d.AttendanceGroupId.HasValue ? groups.GetValueOrDefault(d.AttendanceGroupId.Value)?.AsOf(d.Date) : null;
            var (deadline, status) = IssueStatusResolver.Resolve(d, schedule, group, cutoffs.CutoffUtcFor(d.Date), now);
            var employee = employees.GetValueOrDefault(d.EmployeeId);
            items.Add(new IssueDto
            {
                AttendanceDayId = d.Id, EmployeeId = d.EmployeeId, EmployeeName = employee?.Name ?? string.Empty, WeComAccount = employee?.FindExternalId(ExternalIdProvider.WeCom), Date = d.Date,
                DepartmentName = employee != null ? DepartmentPathText.Join(employee, departments) : null, AttendanceGroupName = row.AttendanceGroupName,
                IssueFlags = d.Figures.IssueFlags, AbsentMinutes = d.Figures.AbsentMinutes, LateMinutes = d.Figures.LateMinutes, EarlyLeaveMinutes = d.Figures.EarlyLeaveMinutes, MakeupDeadlineUtc = deadline, Status = status, Reviewed = row.Reviewed, ReviewKind = row.ReviewKind
            });
        }
        return items;
    }
}
