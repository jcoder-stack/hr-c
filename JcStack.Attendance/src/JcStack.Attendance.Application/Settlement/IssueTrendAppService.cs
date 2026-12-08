using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Microsoft.AspNetCore.Authorization;
using Volo.Abp.Domain.ChangeTracking;

namespace JcStack.Attendance.Settlement;

/// <summary>周期工作台的异常分析：数字可不可信、谁反复出现、有没有人其实是没登记。给到人，所以与核算异常页同一权限。</summary>
[Authorize(AttendancePermissions.Calculation.Default)]
public class IssueTrendAppService : AttendanceAppService, IIssueTrendAppService
{
    private static readonly ScheduleDecidedBy[] ReportedScheduleSources =
        { ScheduleDecidedBy.EmployeeOverride, ScheduleDecidedBy.GroupOverride, ScheduleDecidedBy.MatchedByDefault };

    private readonly PeriodManager _manager;
    private readonly IAttendancePeriodRepository _periods;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IShiftRepository _shifts;
    private readonly IHolidayCalendarRepository _calendars;
    private readonly IPunchRecordRepository _punches;
    private readonly IEmployeeRepository _employees;
    private readonly IDepartmentRepository _departments;
    private readonly IUnboundAccountRepository _unboundAccounts;
    private readonly ILeaveRequestRepository _leaves;
    private readonly IOutingRequestRepository _outings;
    private readonly IBusinessTripRequestRepository _trips;
    private readonly IMakeupRequestRepository _makeups;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IEmployeeRuleObservationRepository _observations;
    private readonly WeComNoRecordFinder _noRecord;

    public IssueTrendAppService(PeriodManager manager, IAttendancePeriodRepository periods, IAttendanceDayRepository days, IEmployeeDayScheduleRepository schedules,
        IAttendanceGroupRepository groups, IShiftRepository shifts, IHolidayCalendarRepository calendars, IPunchRecordRepository punches,
        IEmployeeRepository employees, IDepartmentRepository departments, IUnboundAccountRepository unboundAccounts,
        ILeaveRequestRepository leaves, IOutingRequestRepository outings, IBusinessTripRequestRepository trips, IMakeupRequestRepository makeups,
        ITenantTimeZoneProvider tenantTimeZone, IEmployeeRuleObservationRepository observations, WeComNoRecordFinder noRecord)
    {
        _manager = manager; _periods = periods; _days = days; _schedules = schedules; _groups = groups; _shifts = shifts; _calendars = calendars;
        _punches = punches; _employees = employees; _departments = departments; _unboundAccounts = unboundAccounts;
        _leaves = leaves; _outings = outings; _trips = trips; _makeups = makeups; _tenantTimeZone = tenantTimeZone;
        _observations = observations; _noRecord = noRecord;
    }

    [DisableEntityChangeTracking]
    public virtual async Task<IssueTrendDto> GetAsync(string code)
    {
        var period = await _manager.GetRequiredAsync(code);
        var today = await _manager.GetTodayAsync();
        DateOnly? asOf = !period.IsClosed && period.DateTo >= today ? today.AddDays(-1) : null;
        var from = period.DateFrom;
        var to = asOf ?? period.DateTo;

        var days = await _days.GetIssueAnalysisDaysAsync(from, to, issuesOnly: false);
        var issues = days.Where(d => d.Flags != AttendanceIssueFlags.None).ToList();

        var groups = await _groups.GetListByIdsAsync(days.Select(d => d.AttendanceGroupId).OfType<Guid>().ToHashSet(), includeDetails: true);
        var shiftIds = groups.SelectMany(g => g.ReferencedShiftIds).Concat(issues.Select(d => d.ShiftId).OfType<Guid>()).ToHashSet();
        var shifts = (await _shifts.GetListByIdsAsync(shiftIds, includeDetails: true)).ToDictionary(s => s.Id);
        var markers = await BuildMarkersAsync(groups, shifts, from, to);

        var missing = await _days.GetIssueMissingPunchesAsync(from, to);
        var decidedBy = (await _schedules.GetDecidedByAsync(from, to, ReportedScheduleSources)).ToDictionary(x => (x.EmployeeId, x.Date), x => x.DecidedBy);
        var pending = await LoadPendingAsync(issues.Select(d => d.EmployeeId).Distinct().ToList(), from, to);

        var noRecord = (await _noRecord.FindAsync(period)).PendingDays.Select(d => (d.EmployeeId, d.Date)).ToHashSet();

        var employees = await _employees.GetListByIdsAsync(issues.Select(d => d.EmployeeId).ToHashSet(), includeDetails: true);
        var departments = (await _departments.GetListAsync()).ToDictionary(d => d.Id);

        return new IssueTrendDto
        {
            PeriodCode = period.Code, DateFrom = period.DateFrom, DateTo = period.DateTo, AsOf = asOf,
            Rows = issues.Select(d => new IssueTrendRowDto
            {
                EmployeeId = d.EmployeeId, Date = d.Date, AttendanceGroupId = d.AttendanceGroupId, ShiftId = d.ShiftId, Flags = d.Flags,
                LateMinutes = d.LateMinutes, EarlyLeaveMinutes = d.EarlyLeaveMinutes, AbsentMinutes = d.AbsentMinutes
            }).ToList(),
            Scheduled = days.Where(IssueAnalysis.IsScheduled).GroupBy(d => (d.Date, d.AttendanceGroupId, d.ShiftId))
                .Select(g => new IssueTrendScheduledDto { Date = g.Key.Date, AttendanceGroupId = g.Key.AttendanceGroupId, ShiftId = g.Key.ShiftId, Employees = g.Count() }).ToList(),
            Facts = IssueAnalysis.Facts(days, missing, markers, decidedBy, pending, noRecord).Select(ToDto).ToList(),
            Calendar = markers.Where(m => m.Kind is IssueTrendMarkerKind.Holiday or IssueTrendMarkerKind.MakeupWorkday)
                .Select(m => new IssueTrendCalendarDto { Date = m.Date, AttendanceGroupId = m.AttendanceGroupId, IsWorkday = m.Kind == IssueTrendMarkerKind.MakeupWorkday, Name = m.Name }).ToList(),
            Silent = await BuildSilentAsync(days, employees, from, to, period.DateTo),
            Previous = await BuildPreviousAsync(period, asOf),
            Groups = groups.OrderBy(g => g.Name, StringComparer.Ordinal).Select(g => new IssueTrendNameDto { Id = g.Id, Name = g.Name }).ToList(),
            Shifts = shifts.Values.OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => new IssueTrendNameDto { Id = s.Id, Name = s.Name }).ToList(),
            Employees = employees.Select(e => new IssueTrendEmployeeDto { Id = e.Id, EmployeeNo = e.EmployeeNo, Name = e.Name, DepartmentName = DepartmentPathText.Join(e, departments) }).ToList()
        };
    }

    private async Task<List<IssueTrendMarker>> BuildMarkersAsync(List<AttendanceGroup> groups, Dictionary<Guid, Shift> shifts, DateOnly from, DateOnly to)
    {
        var codes = groups.SelectMany(g => g.ReferencedCalendarCodes).ToHashSet();
        var calendars = new Dictionary<int, IReadOnlyDictionary<string, HolidayCalendar>>();
        var defaults = new Dictionary<int, HolidayCalendar?>();
        var statutoryRest = new HashSet<DateOnly>();
        var region = await GetHolidayRegionAsync();
        for (var year = from.Year; year <= to.Year; year++)
        {
            calendars[year] = (await _calendars.GetActiveListByCodesAsync(codes, year)).ToDictionary(c => c.Code);
            defaults[year] = await _calendars.FindDefaultAsync(year);
            if (await FindCachedStatutoryYearAsync(year) is { Published: true } statutory && StatutoryRegion.Matches(region, statutory.Region))
                statutoryRest.UnionWith(statutory.Entries.Where(e => e.Type is HolidayEntryType.Public or HolidayEntryType.RestCompensation).Select(e => e.Date));
        }
        return IssueTrendMarkers.Build(groups, shifts, calendars, defaults, statutoryRest, from, to);
    }

    private async Task<HashSet<(Guid EmployeeId, DateOnly Date)>> LoadPendingAsync(List<Guid> employeeIds, DateOnly from, DateOnly to)
    {
        const ImportedRequestStatus pending = ImportedRequestStatus.Pending;
        var spans = new List<(Guid EmployeeId, DateOnly From, DateOnly To)>();
        spans.AddRange((await _leaves.GetListAsync(null, from, to, pending, employeeIds)).Select(r => (r.EmployeeId, r.DateFrom, r.DateTo)));
        spans.AddRange((await _outings.GetListAsync(null, from, to, pending, employeeIds)).Select(r => (r.EmployeeId, r.DateFrom, r.DateTo)));
        spans.AddRange((await _trips.GetListAsync(null, from, to, pending, employeeIds)).Select(r => (r.EmployeeId, r.DateFrom, r.DateTo)));
        spans.AddRange((await _makeups.GetListAsync(null, from, to, pending, employeeIds)).Select(r => (r.EmployeeId, r.Date, r.Date)));

        var result = new HashSet<(Guid, DateOnly)>();
        foreach (var span in spans)
            for (var date = span.From > from ? span.From : from; date <= span.To && date <= to; date = date.AddDays(1))
                result.Add((span.EmployeeId, date));
        return result;
    }

    private async Task<List<IssueTrendSilentDto>> BuildSilentAsync(List<IssueAnalysisDay> days, List<Employee> employees, DateOnly from, DateOnly to, DateOnly periodTo)
    {
        var zone = await _tenantTimeZone.GetAsync();
        var punched = await _punches.GetEmployeeIdsWithPunchesAsync(LocalTime.ToUtc(from, TimeSpan.Zero, zone), LocalTime.ToUtc(to.AddDays(1), TimeSpan.Zero, zone));
        var silent = IssueAnalysis.Silent(days, punched.ToHashSet());
        if (silent.Count == 0) return new List<IssueTrendSilentDto>();

        var lastPunches = await _punches.GetLastPunchTimesAsync(silent.Select(s => s.EmployeeId).ToList());
        var latestRoster = await _employees.GetLatestRosterSeenOnAsync();
        var unboundNames = (await _unboundAccounts.GetPagedListAsync(UnboundAccountStatus.Pending, null, 0, int.MaxValue))
            .SelectMany(a => a.SeenNames).ToHashSet(StringComparer.Ordinal);
        var gaps = await LoadReportGapsAsync(days, silent.Select(s => s.EmployeeId).ToHashSet(), from, to, periodTo);
        var byId = employees.ToDictionary(e => e.Id);
        return silent.Where(s => byId.ContainsKey(s.EmployeeId)).Select(s =>
        {
            var employee = byId[s.EmployeeId];
            var gap = gaps.GetValueOrDefault(s.EmployeeId);
            var hasAccount = employee.ExternalIds.Any(x => x.Provider == ExternalIdProvider.WeCom);
            return new IssueTrendSilentDto
            {
                EmployeeId = s.EmployeeId, AbsentDays = s.AbsentDays,
                LastPunchTimeUtc = lastPunches.TryGetValue(s.EmployeeId, out var last) ? last : null,
                HasWeComAccount = hasAccount, HasSameNameUnboundAccount = !hasAccount && unboundNames.Contains(employee.Name),
                InLatestRoster = latestRoster == null ? null : employee.RosterSeenOn == latestRoster,
                WeComReportMissing = gap != null, WeComReportMissingFrom = gap?.From
            };
        }).ToList();
    }

    private async Task<Dictionary<Guid, WeComReportGap?>> LoadReportGapsAsync(List<IssueAnalysisDay> days, HashSet<Guid> employeeIds, DateOnly from, DateOnly to, DateOnly periodTo)
    {
        var reported = (await _observations.GetApiObservedDatesAsync(from, to, Array.Empty<Guid>())).ToHashSet();
        // 观测取到周期终点：今天已有日报的人不算中断，也不算一直没有
        var observed = (await _observations.GetObservedDaysAsync(from, periodTo, employeeIds)).ToLookup(o => o.EmployeeId, o => o.Date);
        var lastBefore = (await _observations.GetLatestBeforeAsync(employeeIds, from)).ToDictionary(o => o.EmployeeId, o => o.Date);
        return days.Where(d => employeeIds.Contains(d.EmployeeId)).GroupBy(d => d.EmployeeId).ToDictionary(g => g.Key, g =>
        {
            var judgable = g.Where(d => d.Kind == DayKind.ScheduledWorkday && reported.Contains(d.Date)).Select(d => d.Date).ToList();
            return WeComNoRecord.ReportGap(judgable, observed[g.Key].ToList(), lastBefore.TryGetValue(g.Key, out var last) ? last : null);
        });
    }

    /// <summary>周期没结束时两边都取周期开始后同样的天数，否则拿半个月跟整月比。</summary>
    private async Task<IssueTrendPreviousDto?> BuildPreviousAsync(AttendancePeriod period, DateOnly? asOf)
    {
        var previous = await _periods.GetContainingAsync(period.DateFrom.AddDays(-1));
        if (previous == null) return null;
        var to = previous.DateTo;
        if (asOf is { } cut)
        {
            var sameDays = previous.DateFrom.AddDays(cut.DayNumber - period.DateFrom.DayNumber);
            if (sameDays < to) to = sameDays;
        }
        if (to < previous.DateFrom || await _days.CountAsync(previous.DateFrom, to) == 0) return null;
        var counts = IssueAnalysis.CountPeople(await _days.GetIssueAnalysisDaysAsync(previous.DateFrom, to, issuesOnly: true));
        return new IssueTrendPreviousDto
        {
            DateFrom = previous.DateFrom, DateTo = to, Absent = counts[IssueAnalysisType.Absent], MissingPunch = counts[IssueAnalysisType.MissingPunch],
            Late = counts[IssueAnalysisType.Late], EarlyLeave = counts[IssueAnalysisType.EarlyLeave], ShiftMismatch = counts[IssueAnalysisType.ShiftMismatch]
        };
    }

    private static IssueTrendFactDto ToDto(IssueFact fact) => new()
    {
        Date = fact.Cluster.Date, AttendanceGroupId = fact.Cluster.AttendanceGroupId, ShiftId = fact.Cluster.ShiftId, Type = fact.Cluster.Type,
        Kind = fact.Kind, Count = fact.Count, Name = fact.Name, PunchCount = fact.PunchCount, UsualPunchCount = fact.UsualPunchCount,
        MissingPunches = (fact.MissingPunches ?? Array.Empty<MissingPunchSlot>())
            .Select(s => new IssueTrendMissingPunchDto { SegmentIndex = s.SegmentIndex, IsCheckOut = s.IsCheckOut }).ToList()
    };
}
