using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

/// <summary>周期汇总场景：按日追加排班行与（可选的）日结果；日结果用单段固定班 08:00–17:30 表达。</summary>
public sealed class SummaryScenario
{
    public static readonly Guid Emp = Guid.NewGuid();
    private readonly List<EmployeeDaySchedule> _schedules = new();
    private readonly List<AttendanceDay> _days = new();
    private readonly Dictionary<DateOnly, int> _makeups = new();
    private int _standard = 480;
    private AttendanceCreditRule _credit = AttendanceCreditRule.None;

    public SummaryScenario Credit(bool publicHolidays, params LeaveType[] leaveTypes) { _credit = new AttendanceCreditRule(publicHolidays, leaveTypes.ToHashSet()); return this; }

    /// <summary>周一至五那套总出勤另用的假别；不调用即与整月同一套。</summary>
    public SummaryScenario WeekdayCredit(params LeaveType[] leaveTypes) { _credit = _credit with { WeekdayLeaveTypes = leaveTypes.ToHashSet() }; return this; }

    private readonly List<(DateOnly Date, DayKind Kind)> _notEmployed = new();
    public SummaryScenario NotEmployed(params (DateOnly Date, DayKind Kind)[] days) { _notEmployed.AddRange(days); return this; }

    private readonly Dictionary<DateOnly, DayKind> _groupPattern = new();
    /// <summary>这一天个人调过班：按本组规律本该是 <paramref name="standard"/>。</summary>
    public SummaryScenario GroupPattern(DateOnly date, DayKind standard) { _groupPattern[date] = standard; return this; }

    public SummaryScenario PublicHolidays(int count, DateOnly from)
    {
        for (var i = 0; i < count; i++) _schedules.Add(Schedule(from.AddDays(i), DayKind.PublicHoliday));
        return this;
    }

    public SummaryScenario Makeups(DateOnly date, int count) { _makeups[date] = count; return this; }

    public SummaryScenario Standard(int minutes) { _standard = minutes; return this; }

    public SummaryScenario Workdays(int count, DateOnly from, Func<DateOnly, DayResult?>? result = null)
    {
        for (var i = 0; i < count; i++) { var d = from.AddDays(i); Workday(d, result?.Invoke(d) ?? Normal()); }
        return this;
    }

    public SummaryScenario Workday(DateOnly date, DayResult? result)
    {
        _schedules.Add(Schedule(date, DayKind.ScheduledWorkday));
        if (result != null) _days.Add(Day(date, DayKind.ScheduledWorkday, result));
        return this;
    }

    /// <summary>按打卡匹配没匹配上的工作日：排班行带 MatchPending，日结果默认全零。</summary>
    public SummaryScenario MatchPendingWorkday(DateOnly date, DayResult? result = null)
    {
        _schedules.Add(Schedule(date, DayKind.ScheduledWorkday, ScheduleDecidedBy.MatchPending));
        _days.Add(Day(date, DayKind.ScheduledWorkday, result ?? DayResult.Empty(0, Array.Empty<WarningOutcome>(), Array.Empty<AppliedRequestOutcome>(), 0)));
        return this;
    }

    public SummaryScenario RestDay(DateOnly date, DayResult? result = null)
    {
        _schedules.Add(Schedule(date, DayKind.RestDay));
        if (result != null) _days.Add(Day(date, DayKind.RestDay, result));
        return this;
    }

    public SummaryScenario PaidRestDay(DateOnly date) { _schedules.Add(Schedule(date, DayKind.PaidRestDay)); return this; }

    public SummaryInput Build(bool shuffle = false)
        => new(shuffle ? _schedules.AsEnumerable().Reverse().ToList() : _schedules, shuffle ? _days.AsEnumerable().Reverse().ToList() : _days, _standard, _credit, _notEmployed, _groupPattern);

    public SummaryResult Run() => PeriodSummarizer.Summarize(Build());

    // ---- DayResult 工厂（一段 570 分钟班次；数值直接给定，不经过核算器） ----
    public static DayResult Normal(int work = 480) => Result(new Seg(work));
    public static DayResult WithSegments(params Seg[] segs) => Result(segs);
    public static DayResult Result(params Seg[] segs) => Result(480, segs);
    public static DayResult Result(int scheduledMinutes, params Seg[] segs)
    {
        var t0 = new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc);
        var outcomes = segs.Select((s, i) => new SegmentOutcome(i, t0, t0.AddHours(9.5), t0, t0.AddHours(9.5), t0, t0.AddHours(9.5), s.Work, s.Late, s.Early, s.Late, s.Early, s.Absent,
            (s.Late > 0 ? AttendanceIssueFlags.Late : 0) | (s.Early > 0 ? AttendanceIssueFlags.EarlyLeave : 0) | (s.MissingIn ? AttendanceIssueFlags.MissingCheckIn : 0) | (s.MissingOut ? AttendanceIssueFlags.MissingCheckOut : 0) | (s.Absent > 0 ? AttendanceIssueFlags.Absent : 0))).ToList();
        var flags = outcomes.Aggregate(AttendanceIssueFlags.None, (f, o) => f | o.Flags);
        var figures = new DayFigures(outcomes.Sum(o => o.WorkMinutes), 0, 0, 0,
            outcomes.Sum(o => o.LateMinutes), outcomes.Sum(o => o.EarlyLeaveMinutes), outcomes.Sum(o => o.AbsentMinutes), scheduledMinutes, segs.Length * 2, flags);
        return new DayResult(figures, outcomes, Array.Empty<AppliedRequestOutcome>(), Array.Empty<WarningOutcome>());
    }
    public static DayResult Presumed(DayResult r) => r with { Mode = SettlementMode.PresumedPresent };
    public static DayResult WithRequests(DayResult r, params AppliedRequestOutcome[] requests)
        => r with { AppliedRequests = requests, Figures = r.Figures with { LeaveMinutes = requests.Where(x => x.Kind == AppliedRequestKind.Leave).Sum(x => x.EffectiveMinutes),
            OutingMinutes = requests.Where(x => x.Kind == AppliedRequestKind.Outing).Sum(x => x.EffectiveMinutes), BusinessTripMinutes = requests.Where(x => x.Kind == AppliedRequestKind.BusinessTrip).Sum(x => x.EffectiveMinutes) } };
    public static AppliedRequestOutcome Leave(LeaveType type, int minutes) => new(AppliedRequestKind.Leave, Guid.NewGuid(), type, minutes, minutes);
    public static AppliedRequestOutcome Outing(int minutes) => new(AppliedRequestKind.Outing, Guid.NewGuid(), null, minutes, minutes);
    public static AppliedRequestOutcome Trip(int minutes) => new(AppliedRequestKind.BusinessTrip, Guid.NewGuid(), null, minutes, minutes);
    public sealed record Seg(int Work, int Late = 0, int Early = 0, int Absent = 0, bool MissingIn = false, bool MissingOut = false);

    private static EmployeeDaySchedule Schedule(DateOnly date, DayKind kind, ScheduleDecidedBy decidedBy = ScheduleDecidedBy.Pattern)
    {
        var t = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        return new EmployeeDaySchedule(Guid.NewGuid(), null, Emp, date, new ScheduleDecision(kind, Guid.NewGuid(), null, AssignmentSource.Manual, decidedBy, t.AddHours(-4), t.AddHours(20)));
    }
    private AttendanceDay Day(DateOnly date, DayKind kind, DayResult r)
    {
        var d = new AttendanceDay(Guid.NewGuid(), null, Emp, date);
        d.Apply(r, 1, kind, Guid.NewGuid(), null, null, null, new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc), _makeups.GetValueOrDefault(date));
        return d;
    }
}
