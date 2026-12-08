using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

/// <summary>全员视角：周期内被申请口径折算过、或请假时刻零碎的申请逐天列出，可按类别筛。数据直接读已核算日，封账周期照查。</summary>
[Authorize(AttendancePermissions.Periods.Default)]
public class AdjustedRequestAppService : AttendanceAppService, IAdjustedRequestAppService
{
    private readonly PeriodManager _manager;
    private readonly PeriodEmployeeScope _scope;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IRequestPolicyRepository _policies;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public AdjustedRequestAppService(PeriodManager manager, PeriodEmployeeScope scope, IAttendanceDayRepository days, IEmployeeRepository employees, IDepartmentRepository departments,
        IRequestPolicyRepository policies, ILeaveRequestRepository leaves, IOutingRequestRepository outings, IBusinessTripRequestRepository trips,
        IEmployeeDayScheduleRepository schedules, ITenantTimeZoneProvider tenantTimeZone)
    {
        _manager = manager; _scope = scope; _days = days; _employees = employees; _departments = departments; _policies = policies;
        _leaves = leaves; _outings = outings; _trips = trips; _schedules = schedules; _tenantTimeZone = tenantTimeZone;
    }

    public virtual async Task<AdjustedRequestListResultDto> GetListAsync(string code, GetAdjustedRequestsInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var employeeIds = IntersectEmployeeScopes(
            await _scope.ResolveAsync(period, input.DepartmentId.HasValue ? new[] { input.DepartmentId.Value } : null, input.IncludeSubDepartments, null),
            await ResolveKeywordEmployeeIdsAsync(input.Filter));

        var count = await _days.GetAdjustedAppliedRequestCountAsync(period.DateFrom, period.DateTo, employeeIds, input.Category);
        var employeeCount = await _days.GetAdjustedAppliedRequestEmployeeCountAsync(period.DateFrom, period.DateTo, employeeIds, input.Category);
        var rows = await _days.GetAdjustedAppliedRequestsAsync(period.DateFrom, period.DateTo, employeeIds, input.Category, input.SkipCount, input.MaxResultCount);
        if (rows.Count == 0) return new AdjustedRequestListResultDto(count, new List<AdjustedRequestDto>(), employeeCount);

        var pageEmployeeIds = rows.Select(r => r.EmployeeId).Distinct().ToList();
        var employees = (await _employees.GetListByIdsAsync(pageEmployeeIds, includeDetails: true)).ToDictionary(e => e.Id);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var policies = new RequestDurationPolicies(await _policies.GetListAsync());
        var requests = await LoadRequestsAsync(period, pageEmployeeIds);
        var tz = await _tenantTimeZone.GetAsync();
        var windows = rows.Any(r => r.FragmentedTime)
            ? (await _schedules.GetListByEmployeesAsync(pageEmployeeIds, period.DateFrom, period.DateTo)).ToDictionary(s => (s.EmployeeId, s.Date))
            : new Dictionary<(Guid, DateOnly), EmployeeDaySchedule>();
        var fragmentedEmployeeIds = rows.Where(r => r.FragmentedTime).Select(r => r.EmployeeId).Distinct().ToList();
        var calculatedDays = fragmentedEmployeeIds.Count > 0
            ? (await _days.GetListByEmployeesAsync(fragmentedEmployeeIds, period.DateFrom, period.DateTo)).ToDictionary(d => (d.EmployeeId, d.Date))
            : new Dictionary<(Guid, DateOnly), AttendanceDay>();

        var items = rows.Select(r =>
        {
            var employee = employees.GetValueOrDefault(r.EmployeeId);
            requests.TryGetValue(r.RequestId, out var request);
            var cover = r.FragmentedTime && request?.Interval is { } interval && windows.TryGetValue((r.EmployeeId, r.Date), out var schedule) && calculatedDays.TryGetValue((r.EmployeeId, r.Date), out var day)
                ? RequestDayCover.Shown(interval, schedule, day) : null;
            return new AdjustedRequestDto
            {
                EmployeeId = r.EmployeeId, EmployeeName = employee?.Name ?? string.Empty, WeComAccount = employee?.FindExternalId(ExternalIdProvider.WeCom),
                DepartmentName = employee != null ? DepartmentPathText.Join(employee, departments) : null,
                Date = r.Date, RequestId = r.RequestId, Kind = r.Kind, LeaveType = r.LeaveType, RawMinutes = r.RawMinutes, EffectiveMinutes = r.EffectiveMinutes,
                Adjustment = RequestAdjustmentDtoMapper.ToDto(RequestAdjustment.Explain(r.RawMinutes, r.EffectiveMinutes, policies.For(r.Kind, r.LeaveType), r.ChainMinutes, r.FragmentedTime, r.StatedPreferred, r.OutsideShiftMinutes), cover, tz),
                RequestDateFrom = request?.DateFrom, RequestDateTo = request?.DateTo, StatedText = request?.StatedText
            };
        }).ToList();
        return new AdjustedRequestListResultDto(count, items, employeeCount);
    }

    private sealed record RequestInfo(DateOnly DateFrom, DateOnly DateTo, string StatedText, UtcInterval? Interval = null);

    // 核算只采用已通过的单，但单据后来可能被撤销，状态不筛：照样要给出原单的日期与时长原文
    private async Task<Dictionary<Guid, RequestInfo>> LoadRequestsAsync(AttendancePeriod period, IReadOnlyCollection<Guid> employeeIds)
    {
        var result = new Dictionary<Guid, RequestInfo>();
        foreach (var l in await _leaves.GetListAsync(null, period.DateFrom, period.DateTo, null, employeeIds)) result[l.Id] = new RequestInfo(l.DateFrom, l.DateTo, l.StatedText, l.StartUtc is { } s && l.EndUtc is { } e ? new UtcInterval(s, e) : null);
        foreach (var o in await _outings.GetListAsync(null, period.DateFrom, period.DateTo, null, employeeIds)) result[o.Id] = new RequestInfo(o.DateFrom, o.DateTo, o.StatedText);
        foreach (var t in await _trips.GetListAsync(null, period.DateFrom, period.DateTo, null, employeeIds)) result[t.Id] = new RequestInfo(t.DateFrom, t.DateTo, t.StatedText);
        return result;
    }
}
