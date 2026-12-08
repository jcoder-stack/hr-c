using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using JcStack.Attendance.Timing;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Settlement;

/// <summary>文员表里认出的人。</summary>
public sealed record FrontlineMatch(FrontlinePerson Person, string Source, Employee Employee);

/// <summary>文员表里认不出的人：<c>NotFound</c> 本期没有这个名字，<c>Duplicate</c> 重名。</summary>
public sealed record FrontlineUnmatched(FrontlinePerson Person, string Source, string Reason);

/// <summary>一线人员对账与加班核对共用的两件事：文员表里的人认成员工，以及系统这边每人每天比对要看的那一份。</summary>
public class FrontlineSystemDays : ITransientDependency
{
    private readonly IEmployeePeriodSummaryRepository _summaries;
    private readonly IEmployeeRepository _employees;
    private readonly IAttendanceDayRepository _days;
    private readonly IEmployeeDayScheduleRepository _schedules;
    private readonly IAttendanceGroupRepository _groups;
    private readonly IScheduleOverrideRepository _overrides;
    private readonly IShiftRepository _shifts;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly ISettingProvider _settings;
    private readonly OvertimeReviewLoader _review;

    public FrontlineSystemDays(IEmployeePeriodSummaryRepository summaries, IEmployeeRepository employees, IAttendanceDayRepository days, IEmployeeDayScheduleRepository schedules,
        IAttendanceGroupRepository groups, IScheduleOverrideRepository overrides, IShiftRepository shifts, ITenantTimeZoneProvider tenantTimeZone, ISettingProvider settings,
        OvertimeReviewLoader review)
    {
        _summaries = summaries; _employees = employees; _days = days; _schedules = schedules; _groups = groups; _overrides = overrides; _shifts = shifts;
        _tenantTimeZone = tenantTimeZone; _settings = settings; _review = review;
    }

    /// <summary>参与比对的各张表里的人，只留周期内的天；月份对不上等跳过的表不算。</summary>
    public static List<(FrontlinePerson Person, string Source)> UsedPeople(IEnumerable<FrontlineSheetFile> files, AttendancePeriod period)
    {
        var month = new DateOnly(period.DateFrom.Year, period.DateFrom.Month, 1);
        return FrontlineSheetFiles.UsedPeople(files, month).Select(x => (Within(x.Person, period), $"{x.File.FileName}·{x.Sheet.SheetName}")).ToList();
    }

    /// <summary>按姓名（去空白）在本期有汇总的人里认人，重名或查无此人的列进认不出。</summary>
    public virtual async Task<(Dictionary<Guid, EmployeePeriodSummary> Summaries, List<FrontlineMatch> Matched, List<FrontlineUnmatched> Unmatched)> MatchAsync(
        AttendancePeriod period, IEnumerable<(FrontlinePerson Person, string Source)> people)
    {
        var summaries = (await _summaries.GetListByPeriodAsync(period.Id)).ToDictionary(s => s.EmployeeId);
        var employees = await _employees.GetListByIdsAsync(summaries.Keys.ToList(), includeDetails: true);
        var byName = employees.GroupBy(e => Normalize(e.Name)).ToDictionary(g => g.Key, g => g.ToList());
        var matched = new List<FrontlineMatch>();
        var unmatched = new List<FrontlineUnmatched>();
        foreach (var (person, source) in people)
        {
            var hits = byName.GetValueOrDefault(person.Name);
            if (hits is { Count: 1 }) matched.Add(new FrontlineMatch(person, source, hits[0]));
            else unmatched.Add(new FrontlineUnmatched(person, source, hits == null ? "NotFound" : "Duplicate"));
        }
        return (summaries, matched, unmatched);
    }

    /// <summary>文员表各人各天折出的加班分钟，与逐日比对同一个口径；人工核算的人不比对，不算。</summary>
    public static Dictionary<(Guid EmployeeId, DateOnly Date), int> ClerkMinutes(IEnumerable<FrontlineMatch> matched, IReadOnlyDictionary<Guid, EmployeePeriodSummary> summaries,
        IReadOnlyDictionary<Guid, Dictionary<DateOnly, FrontlineOurDay>> ours)
    {
        var map = new Dictionary<(Guid, DateOnly), int>();
        foreach (var (person, _, employee) in matched)
        {
            if (summaries.GetValueOrDefault(employee.Id)?.SettlementMode == SettlementMode.Manual) continue;
            var days = ours.GetValueOrDefault(employee.Id);
            foreach (var (date, cell) in person.Days)
                if (FrontlineComparer.ClerkOvertime(cell, person.OvertimeOn(date), days?.GetValueOrDefault(date) ?? FrontlineOurDay.None) is { } hours)
                    map[(employee.Id, date)] = (int)Math.Round(hours * 60m);
        }
        return map;
    }

    /// <summary>系统这边每人每天：日结果，以及比对与以文员为准要看的那一份（加班取打卡算出的）。没有排班行的天不在里面。</summary>
    public virtual async Task<(Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceDay> Days, Dictionary<Guid, Dictionary<DateOnly, FrontlineOurDay>> Ours)> LoadAsync(
        IReadOnlyCollection<Guid> ids, DateOnly from, DateOnly to)
    {
        var days = (await _days.GetListByEmployeesAsync(ids, from, to)).ToDictionary(d => (d.EmployeeId, d.Date));
        var schedules = await _schedules.GetListByEmployeesAsync(ids, from, to);
        var workdays = schedules.Where(s => s.Kind == DayKind.ScheduledWorkday).GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => (ISet<DateOnly>)g.Select(s => s.Date).ToHashSet());
        var groupIds = schedules.Where(s => s.AttendanceGroupId.HasValue).Select(s => s.AttendanceGroupId!.Value).Distinct().ToList();
        var groups = (await _groups.GetListByIdsAsync(groupIds)).ToDictionary(g => g.Id);
        var shifts = (await _shifts.GetListByIdsAsync(schedules.Where(s => s.ShiftId.HasValue).Select(s => s.ShiftId!.Value).Distinct().ToList(), includeDetails: true)).ToDictionary(x => x.Id);
        var tz = await _tenantTimeZone.GetAsync();
        var overrides = (await _overrides.GetListInRangeAsync(ids, from, to)).Where(o => o.Scope == ScheduleOverrideScope.Employee).ToDictionary(o => (o.TargetId, o.Date));
        // 与核算同一个判断：计薪方式开了周六记加班的人，周六排班工作日整天记加班
        var saturdayPayTypes = SaturdayOvertimePayTypes.Parse(await _settings.GetOrNullAsync(AttendanceSettings.CalcSaturdayOvertimePayTypes));
        var saturdayEmployees = saturdayPayTypes.Count == 0 ? new HashSet<Guid>()
            : (await _employees.GetListByIdsAsync(ids.ToList())).Where(e => e.PayType is { } t && saturdayPayTypes.Contains(t)).Select(e => e.Id).ToHashSet();

        var ours = schedules.GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.ToDictionary(s => s.Date, s =>
        {
            var day = days.GetValueOrDefault((s.EmployeeId, s.Date));
            var group = s.AttendanceGroupId is { } groupId ? groups.GetValueOrDefault(groupId)?.AsOf(s.Date) : null;
            var counted = group?.CountsOvertime() == true;
            var shift = s.ShiftId is { } shiftOf ? shifts.GetValueOrDefault(shiftOf)?.AsOf(s.Date) : null;
            var schedule = overrides.GetValueOrDefault((s.EmployeeId, s.Date));
            var context = new FrontlineOurDay(s.Kind, 0m, Array.Empty<LeaveType>(), 0, false, OvertimeCounted: counted, WorkdayShiftId: group?.WorkPattern.WorkdayShiftIdOn(s.Date),
                HrOverride: schedule is { CorrectionId: null }, ClerkWorkday: schedule is { CorrectionId: not null, Kind: ScheduleOverrideKind.ScheduledWorkday },
                WholeDayOvertime: counted && s.Kind == DayKind.ScheduledWorkday && s.Date.DayOfWeek == DayOfWeek.Saturday && saturdayEmployees.Contains(s.EmployeeId));
            return day == null
                ? context
                : context with
                {
                    WorkHours = FrontlineComparer.Round(day.Figures.TotalWorkMinutes / 60m),
                    Leaves = day.AppliedRequests.Where(a => a.Kind == AppliedRequestKind.Leave && a.LeaveType.HasValue && a.EffectiveMinutes > 0).Select(a => a.LeaveType!.Value).Distinct().ToList(),
                    AbsentMinutes = day.Figures.AbsentMinutes,
                    LeaveMinutes = day.AppliedRequests.Where(a => a.Kind == AppliedRequestKind.Leave && a.LeaveType.HasValue).Sum(a => a.EffectiveMinutes),
                    Pending = PeriodSummarizer.IsShiftMismatchPending(day, workdays.GetValueOrDefault(s.EmployeeId) ?? new HashSet<DateOnly>()),
                    OvertimeHours = counted ? FrontlineComparer.Round(day.Figures.OvertimeMinutes / 60m) : 0m,
                    RegularMinutes = ClerkDayOverride.RegularMinutes(shift, s, counted, tz, day.Figures.ScheduledMinutes)
                };
        }));
        return (days, ours);
    }

    /// <summary>逐日加班换成计入月报的数，与月汇总一致；有核对决定的天记下依据。</summary>
    public virtual async Task<Dictionary<Guid, Dictionary<DateOnly, FrontlineOurDay>>> WithReviewAsync(IReadOnlyCollection<Guid> ids, DateOnly from, DateOnly to,
        Dictionary<(Guid EmployeeId, DateOnly Date), AttendanceDay> days, Dictionary<Guid, Dictionary<DateOnly, FrontlineOurDay>> ours,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), int> clerkMinutes)
    {
        var review = (await _review.LoadAsync(ids, from, to, days.Values, clerkMinutes)).ToDictionary(r => (r.EmployeeId, r.Date));
        return ours.ToDictionary(p => p.Key, p => p.Value.ToDictionary(d => d.Key, d =>
        {
            var row = review.GetValueOrDefault((p.Key, d.Key));
            var our = d.Value with { OvertimeBasis = row?.Decision?.Basis };
            return d.Value.OvertimeCounted && days.ContainsKey((p.Key, d.Key))
                ? our with { OvertimeHours = FrontlineComparer.Round((row?.Verdict.EffectiveMinutes ?? 0) / 60m) }
                : our;
        }));
    }

    /// <summary>只比周期内的天：产品A的表会多带下月 1 号。</summary>
    private static FrontlinePerson Within(FrontlinePerson person, AttendancePeriod period)
        => person with { Days = person.Days.Where(d => d.Key >= period.DateFrom && d.Key <= period.DateTo).ToDictionary(d => d.Key, d => d.Value) };

    private static string Normalize(string s) => new(s.Where(ch => !char.IsWhiteSpace(ch)).ToArray());
}
