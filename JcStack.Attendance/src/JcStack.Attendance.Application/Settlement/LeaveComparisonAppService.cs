using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using JcStack.Attendance.Users;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Settlement;

[Authorize(AttendancePermissions.Periods.Default)]
public class LeaveComparisonAppService : AttendanceAppService, ILeaveComparisonAppService
{
    /// <summary>企微时长按 0.1 小时显示，差不到 6 分钟是显示精度，不算不一致。</summary>
    private const int StatedPrecisionMinutes = 6;

    private readonly PeriodManager _manager;
    private readonly PeriodEmployeeScope _scope;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly ICorrectionRepository _corrections;
    private readonly CorrectionManager _correctionManager;
    private readonly IUserDisplayNameResolver _userNames;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IRequestPolicyRepository _policies;
    private readonly AttendanceDayManager _dayManager;

    public LeaveComparisonAppService(PeriodManager manager, PeriodEmployeeScope scope, IAttendanceDayRepository days, IEmployeeRepository employees, IDepartmentRepository departments,
        ILeaveRequestRepository leaves, IEmployeeDayScheduleRepository schedules, ICorrectionRepository corrections, CorrectionManager correctionManager,
        IUserDisplayNameResolver userNames, ITenantTimeZoneProvider tenantTimeZone, IRequestPolicyRepository policies, AttendanceDayManager dayManager)
    {
        _manager = manager; _scope = scope; _days = days; _employees = employees; _departments = departments; _leaves = leaves; _schedules = schedules;
        _corrections = corrections; _correctionManager = correctionManager; _userNames = userNames; _tenantTimeZone = tenantTimeZone; _policies = policies; _dayManager = dayManager;
    }

    public virtual async Task<LeaveComparisonListResultDto> GetListAsync(string code, GetLeaveComparisonsInput input)
    {
        var period = await _manager.GetRequiredAsync(code);
        var employeeIds = IntersectEmployeeScopes(
            await _scope.ResolveAsync(period, input.DepartmentId.HasValue ? new[] { input.DepartmentId.Value } : null, input.IncludeSubDepartments, null),
            await ResolveKeywordEmployeeIdsAsync(input.Filter));
        var all = await CompareAsync(period, employeeIds);

        var matched = all.Where(c => c.Tab == input.Tab && (input.Status == null || c.Status == input.Status)).ToList();
        var page = matched.OrderBy(c => c.Status).ThenBy(c => c.Leave.StartUtc).ThenBy(c => c.Leave.Id).Skip(input.SkipCount).Take(input.MaxResultCount).ToList();
        var items = await ToDtosAsync(page);
        return new LeaveComparisonListResultDto(matched.Count, items,
            all.Count(c => c.Tab == LeaveComparisonTab.SingleDay && c.Status == LeaveComparisonStatus.Pending),
            all.Count(c => c.Tab == LeaveComparisonTab.CrossDay && c.Status == LeaveComparisonStatus.Pending));
    }

    [Authorize(AttendancePermissions.Corrections.Create)]
    public virtual async Task DecideAsync(string code, Guid leaveRequestId, DecideLeaveComparisonInput input)
    {
        var (leave, comparison) = await GetComparableAsync(code, leaveRequestId);
        if (input.Side == LeaveDurationSide.Stated && comparison.Tab == LeaveComparisonTab.CrossDay)
            throw new BusinessException(AttendanceErrorCodes.LeaveComparisonNotEligible);

        // 改选：先撤掉之前的选择，留痕里能看到每一次的选择与撤回
        foreach (var previous in await ActiveDecisionsAsync(leave))
            await _correctionManager.RevokeAsync(previous, CurrentUser.Id, "假勤对比改选");
        var reason = input.Remark.IsNullOrWhiteSpace()
            ? $"假勤对比：以{(input.Side == LeaveDurationSide.Stated ? "企微 " + leave.StatedText : "系统 " + FormatHours(comparison.SystemMinutes))}为准"
            : input.Remark!;
        var payload = new LeaveDurationPayload(leave.ExternalRecordId, input.Side, leave.StatedDuration, leave.StatedUnit);
        await _correctionManager.CreateAsync(new CorrectionDraft(leave.EmployeeId, comparison.From, comparison.To, payload, reason), Array.Empty<CorrectionAttachmentSource>());
    }

    [Authorize(AttendancePermissions.Corrections.Revoke)]
    public virtual async Task RevokeAsync(string code, Guid leaveRequestId)
    {
        var leave = await _leaves.GetAsync(leaveRequestId);
        var active = await ActiveDecisionsAsync(leave);
        if (active.Count == 0) throw new BusinessException(AttendanceErrorCodes.CorrectionNothingToRevoke);
        foreach (var decision in active) await _correctionManager.RevokeAsync(decision, CurrentUser.Id, "撤回假勤对比的选择");
    }

    private sealed record Comparison(LeaveRequest Leave, LeaveComparisonTab Tab, DateOnly From, DateOnly To, int DayCount,
        int StatedMinutes, int SystemMinutes, int CountedMinutes, LeaveComparisonStatus Status, AttendanceCorrection? Decision, LeaveDurationPayload? Stale);

    private async Task<(LeaveRequest Leave, Comparison Comparison)> GetComparableAsync(string code, Guid leaveRequestId)
    {
        var period = await _manager.GetRequiredAsync(code);
        var leave = await _leaves.GetAsync(leaveRequestId);
        var comparison = (await CompareAsync(period, new List<Guid> { leave.EmployeeId })).FirstOrDefault(c => c.Leave.Id == leaveRequestId)
            ?? throw new BusinessException(AttendanceErrorCodes.LeaveComparisonNotEligible);
        return (leave, comparison);
    }

    private async Task<List<AttendanceCorrection>> ActiveDecisionsAsync(LeaveRequest leave)
        => (await _corrections.GetListByEmployeeAsync(leave.EmployeeId, leave.DateFrom, leave.DateTo, activeOnly: true))
            .Where(c => c.Kind == CorrectionKind.LeaveDuration && ((LeaveDurationPayload)c.ReadPayload()).ExternalRecordId == leave.ExternalRecordId)
            .ToList();

    /// <summary>周期内按时刻请、已通过的请假逐张对照：企微统计时长与系统核算差满显示精度，或 HR 已经选过的，才列出。
    /// 一天内与跨天按单据时段是否落在某天排班的归属窗口里分，与核算判断能否以企微为准的口径一致。</summary>
    private async Task<List<Comparison>> CompareAsync(AttendancePeriod period, List<Guid>? employeeIds)
    {
        var leaves = (await _leaves.GetListAsync(null, period.DateFrom, period.DateTo, ImportedRequestStatus.Approved, employeeIds))
            .Where(l => l.Granularity == RequestGranularity.Hourly && l.StartUtc.HasValue && l.EndUtc.HasValue).ToList();
        if (leaves.Count == 0) return new List<Comparison>();

        var from = leaves.Min(l => l.DateFrom).AddDays(-1);
        var to = leaves.Max(l => l.DateTo).AddDays(1);
        var rows = (await _days.GetAppliedLeavesAsync(from, to, leaves.Select(l => l.Id).ToList())).ToLookup(r => r.RequestId);
        var leaveEmployeeIds = leaves.Select(l => l.EmployeeId).Distinct().ToList();
        var windows = (await _schedules.GetListByEmployeesAsync(leaveEmployeeIds, from, to)).ToLookup(s => s.EmployeeId);
        var decisions = (await _corrections.GetCalculationEffectsAsync(leaveEmployeeIds, from, to))
            .Where(c => c.Kind == CorrectionKind.LeaveDuration)
            .Select(c => (Correction: c, Payload: (LeaveDurationPayload)c.ReadPayload()))
            .ToLookup(x => x.Payload.ExternalRecordId);
        var standardDay = await SettingProvider.GetAsync<int>(AttendanceSettings.StandardWorkdayMinutes);

        var result = new List<Comparison>();
        foreach (var leave in leaves)
        {
            var applied = rows[leave.Id].ToList();
            if (applied.Count == 0) continue;
            var singleDay = windows[leave.EmployeeId].Any(s => s.WindowStartUtc <= leave.StartUtc && leave.EndUtc <= s.WindowEndUtc);
            var system = applied.Sum(r => r.SystemMinutes ?? r.EffectiveMinutes);
            var dayMinutes = singleDay && applied.Count == 1 ? applied[0].ScheduledMinutes : standardDay;
            var stated = (int)Math.Round(leave.StatedUnit == DurationUnit.Days ? leave.StatedDuration * dayMinutes : leave.StatedDuration * 60);
            var latest = decisions[leave.ExternalRecordId].OrderByDescending(x => x.Correction.CreationTime).FirstOrDefault();
            var valid = latest.Correction != null && latest.Payload.Matches(leave);
            if (Math.Abs(stated - system) < StatedPrecisionMinutes && latest.Correction == null) continue;
            result.Add(new Comparison(leave, singleDay ? LeaveComparisonTab.SingleDay : LeaveComparisonTab.CrossDay,
                applied.Min(r => r.Date), applied.Max(r => r.Date), applied.Count, stated, system, applied.Sum(r => r.EffectiveMinutes),
                valid ? LeaveComparisonStatus.Decided : LeaveComparisonStatus.Pending,
                valid ? latest.Correction : null, latest.Correction != null && !valid ? latest.Payload : null));
        }
        return result;
    }

    private async Task<List<LeaveComparisonDto>> ToDtosAsync(List<Comparison> page)
    {
        if (page.Count == 0) return new List<LeaveComparisonDto>();
        var employees = (await _employees.GetListByIdsAsync(page.Select(c => c.Leave.EmployeeId).Distinct().ToList(), includeDetails: true)).ToDictionary(e => e.Id);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);
        var names = await _userNames.ResolveAsync(page.Where(c => c.Decision?.CreatorId != null).Select(c => c.Decision!.CreatorId!.Value).Distinct().ToList());
        var tz = await _tenantTimeZone.GetAsync();
        var pageEmployeeIds = page.Select(c => c.Leave.EmployeeId).Distinct().ToList();
        var from = page.Min(c => c.Leave.DateFrom).AddDays(-1);
        var to = page.Max(c => c.Leave.DateTo).AddDays(1);
        var days = (await _days.GetListByEmployeesAsync(pageEmployeeIds, from, to)).ToLookup(d => d.EmployeeId);
        var schedules = (await _schedules.GetListByEmployeesAsync(pageEmployeeIds, from, to)).ToLookup(s => s.EmployeeId);
        var policies = new RequestDurationPolicies(await _policies.GetListAsync());
        var shifts = new Dictionary<(Guid, DateOnly), UtcInterval>();
        foreach (var byEmployee in page.Where(c => c.Tab == LeaveComparisonTab.SingleDay).GroupBy(c => c.Leave.EmployeeId))
            foreach (var (date, span) in await _dayManager.GetShiftSpansAsync(byEmployee.Key, byEmployee.Select(c => c.From).ToHashSet()))
                shifts[(byEmployee.Key, date)] = span;
        return page.Select(c =>
        {
            var employee = employees.GetValueOrDefault(c.Leave.EmployeeId);
            return new LeaveComparisonDto
            {
                EmployeeId = c.Leave.EmployeeId, EmployeeName = employee?.Name ?? string.Empty, WeComAccount = employee?.FindExternalId(ExternalIdProvider.WeCom),
                DepartmentName = employee != null ? DepartmentPathText.Join(employee, departments) : null,
                LeaveRequestId = c.Leave.Id, LeaveType = c.Leave.LeaveType,
                StartLocal = LocalTime.ToLocal(c.Leave.StartUtc!.Value, tz), EndLocal = LocalTime.ToLocal(c.Leave.EndUtc!.Value, tz),
                StatedText = c.Leave.StatedText, Reason = c.Leave.Reason,
                StatedMinutes = c.StatedMinutes, SystemMinutes = c.SystemMinutes, CountedMinutes = c.CountedMinutes, DiffMinutes = c.StatedMinutes - c.SystemMinutes,
                DayCount = c.DayCount, Status = c.Status,
                Basis = c.Tab == LeaveComparisonTab.SingleDay
                    ? SingleDayBasis(c.Leave, days[c.Leave.EmployeeId], shifts, policies, tz)
                    : CrossDayBasis(c.Leave, days[c.Leave.EmployeeId], schedules[c.Leave.EmployeeId]),
                Decision = c.Decision is { } d ? new LeaveComparisonDecisionDto
                {
                    CorrectionId = d.Id, Side = ((LeaveDurationPayload)d.ReadPayload()).Side,
                    DecidedByName = d.CreatorId.HasValue ? names.GetValueOrDefault(d.CreatorId.Value) : null, DecidedAt = d.CreationTime
                } : null,
                StaleStatedText = c.Stale is { } s ? $"{s.StatedDuration.ToString("0.##", CultureInfo.InvariantCulture)}{(s.StatedUnit == DurationUnit.Days ? "天" : "小时")}" : null
            };
        }).ToList();
    }

    /// <summary>一天内的单：当天班次（弹性班已按到岗顺延）、单据落在班内的时段、班外不计与扣掉的分钟，以及申请口径的折算原因。
    /// 选了企微的单按系统本来算的分钟解释，依据说的永远是系统这一边。</summary>
    private static LeaveComparisonBasisDto? SingleDayBasis(LeaveRequest leave, IEnumerable<AttendanceDay> days, Dictionary<(Guid, DateOnly), UtcInterval> shifts,
        RequestDurationPolicies policies, TimeZoneInfo tz)
    {
        var day = days.FirstOrDefault(d => d.AppliedRequests.Any(a => a.Kind == AppliedRequestKind.Leave && a.RequestId == leave.Id));
        if (day == null || day.Segments.Count == 0 || !shifts.TryGetValue((day.EmployeeId, day.Date), out var shift)) return null;
        var applied = day.AppliedRequests.First(a => a.Kind == AppliedRequestKind.Leave && a.RequestId == leave.Id);
        var (start, end) = (leave.StartUtc!.Value, leave.EndUtc!.Value);
        var (shiftStart, shiftEnd) = (shift.Start, shift.End);
        var inStart = start > shiftStart ? start : shiftStart;
        var inEnd = end < shiftEnd ? end : shiftEnd;
        var span = inEnd > inStart ? (int)(inEnd - inStart).TotalMinutes : 0;
        var system = applied.SystemMinutes ?? applied.EffectiveMinutes;
        string Clock(DateTime utc) => LocalTime.ToLocal(utc, tz).ToString("HH:mm");
        return new LeaveComparisonBasisDto
        {
            ShiftStartLocal = Clock(shiftStart), ShiftEndLocal = Clock(shiftEnd),
            // 弹性班的班段从最早可到岗时刻起算，按到岗收窄后上班时刻比它晚就是顺延过；固定班两者相同
            ShiftShifted = shiftStart != day.Segments.Min(x => x.PlannedStartUtc),
            InShiftStartLocal = span > 0 ? Clock(inStart) : null, InShiftEndLocal = span > 0 ? Clock(inEnd) : null,
            BeforeShiftMinutes = Math.Max(0, (int)((end < shiftStart ? end : shiftStart) - start).TotalMinutes),
            AfterShiftMinutes = Math.Max(0, (int)(end - (start > shiftEnd ? start : shiftEnd)).TotalMinutes),
            // 原始分钟含班外照单据计入的部分，班内部分要减掉它再比
            OutsideShiftCounted = applied.OutsideShiftMinutes > 0,
            DeductedMinutes = Math.Max(0, span - (applied.RawMinutes - applied.OutsideShiftMinutes)),
            InShiftMinutes = applied.RawMinutes - applied.OutsideShiftMinutes,
            Adjustment = RequestAdjustmentDtoMapper.ToDto(RequestAdjustment.Explain(applied.RawMinutes - applied.OutsideShiftMinutes, system - applied.OutsideShiftMinutes,
                policies.For(AppliedRequestKind.Leave, leave.LeaveType), applied.ChainMinutes))
        };
    }

    /// <summary>跨天的单：计入了几个排班日，单据日期范围里哪些日子没计、当天是什么日子（休息日、节假日或没排班）。</summary>
    private static LeaveComparisonBasisDto CrossDayBasis(LeaveRequest leave, IEnumerable<AttendanceDay> days, IEnumerable<EmployeeDaySchedule> schedules)
    {
        var counted = days.Where(d => d.AppliedRequests.Any(a => a.Kind == AppliedRequestKind.Leave && a.RequestId == leave.Id && (a.SystemMinutes ?? a.EffectiveMinutes) > 0))
            .Select(d => d.Date).ToHashSet();
        var kinds = schedules.GroupBy(s => s.Date).ToDictionary(g => g.Key, g => g.First().Kind);
        var skipped = new List<LeaveComparisonSkippedDayDto>();
        for (var date = leave.DateFrom; date <= leave.DateTo; date = date.AddDays(1))
            if (!counted.Contains(date)) skipped.Add(new LeaveComparisonSkippedDayDto { Date = date, Kind = kinds.TryGetValue(date, out var k) ? k : null });
        return new LeaveComparisonBasisDto { CountedDays = counted.Count, SkippedDays = skipped };
    }

    private static string FormatHours(int minutes) => $"{(minutes / 60m).ToString("0.##", CultureInfo.InvariantCulture)}小时";
}
