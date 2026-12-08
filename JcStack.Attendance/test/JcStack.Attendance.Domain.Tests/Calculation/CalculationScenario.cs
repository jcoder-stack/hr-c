using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Calculation;

/// <summary>场景构建器：固定日期 2026-01-05（周一），租户时区 Asia/Shanghai；时间串 "HH:mm"、"1.HH:mm"（次日）或 "-1.HH:mm"（前一天）。
/// 游离卡与卡对按场景里的全部卡配对得出，前一天、次日的卡只参与配对，落在窗口外的不进核算。</summary>
public sealed class CalculationScenario
{
    public static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    public static readonly DateOnly Day = new(2026, 1, 5);
    public static readonly Guid Emp = Guid.Parse("22222222-0000-0000-0000-000000000001");

    public static Shift FX2(int tolerance = 0) => Fixed("FX2", tolerance, ("08:00", "17:30"));
    public static Shift FX4(int tolerance = 0) => Fixed("FX4", tolerance, ("08:00", "11:50"), ("13:20", "17:30"));
    public static Shift FX3(int tolerance = 0) => Fixed("FX3", tolerance, ("08:00", "12:00"), ("13:00", "15:00"), ("15:30", "17:30"));
    public static Shift NIGHT(int tolerance = 0) => Fixed("NIGHT", tolerance, ("20:00", "1.02:00"), ("1.04:00", "1.08:00"));
    public static Shift FL(int tolerance = 0) => Shift.CreateFlexible(Guid.NewGuid(), null, "FL", "FL", 2, TimeSpan.FromHours(8), TimeSpan.FromHours(9), 570, null, null, tolerance, 0);
    public static Shift FL4(int tolerance = 0) => Shift.CreateFlexible(Guid.NewGuid(), null, "FL4", "FL4", 4, TimeSpan.FromHours(8), TimeSpan.FromHours(9), 510, TimeSpan.FromHours(12), TimeSpan.FromHours(13), tolerance, 0);
    /// <summary>与 FL 同形态但配了午休：净工时 480 + 休息 12:00–13:30，等价于真实的 FL-0800-1730。</summary>
    public static Shift FLR(int tolerance = 0) => Shift.CreateFlexible(Guid.NewGuid(), null, "FLR", "FLR", 2, TimeSpan.FromHours(8), TimeSpan.FromHours(9), 480, TimeSpan.FromHours(12), TimeSpan.FromHours(13.5), tolerance, 0);
    /// <summary>9:00–18:30、午休 12:00–13:30 的单段班：上午 3 小时、下午 5 小时，按午休切与按工时对半切结果不同。</summary>
    public static Shift OFFICE9() => Fixed("OFFICE9", 0, ("09:00", "18:30")).SetLunch(TimeSpan.FromHours(12), TimeSpan.FromHours(13.5));
    /// <summary>考勤组1：四次卡，班内休息 10:00–10:10、15:30–15:40，净 480 分。</summary>
    public static Shift BREAKS() => WithBreaks("BREAKS", ("08:00", "11:40"), ("13:00", "17:40"));
    /// <summary>考勤组2：段不同、休息相同，净工时也是 480 分。</summary>
    public static Shift BREAKS2() => WithBreaks("BREAKS2", ("08:00", "11:50"), ("13:10", "17:40"));
    private static Shift WithBreaks(string code, params (string s, string e)[] segs)
        => Shift.CreateFixed(Guid.NewGuid(), null, code, code, segs.Select((x, i) => new CheckInSegment(i, ParseSpan(x.s), ParseSpan(x.e))).ToList(), 0, 0,
            restBreaks: new[] { new ShiftRestBreak(ParseSpan("10:00"), ParseSpan("10:10")), new ShiftRestBreak(ParseSpan("15:30"), ParseSpan("15:40")) });
    public static Shift FREE() => Shift.CreateFree(Guid.NewGuid(), null, "FREE", "自由打卡");

    private static Shift Fixed(string code, int tolerance, params (string s, string e)[] segs)
        => Shift.CreateFixed(Guid.NewGuid(), null, code, code, segs.Select((x, i) => new CheckInSegment(i, ParseSpan(x.s), ParseSpan(x.e))).ToList(), tolerance, 0);
    private static TimeSpan ParseSpan(string t) => t.StartsWith("1.") ? TimeSpan.Parse(t[2..]) + TimeSpan.FromHours(24) : TimeSpan.Parse(t);

    public static DateTime Utc(string t, DateOnly? date = null)
    {
        var d = date ?? Day;
        if (t.StartsWith("1.")) { d = d.AddDays(1); t = t[2..]; }
        else if (t.StartsWith("-1.")) { d = d.AddDays(-1); t = t[3..]; }
        return LocalTime.ToUtc(d, TimeSpan.Parse(t), Tz);
    }

    private readonly Shift _shift;
    private readonly AttendanceGroup _group;
    private DayKind _kind = DayKind.ScheduledWorkday;
    private DateOnly _date = Day;
    private readonly List<PunchRecord> _punches = new();
    private readonly List<LeaveRequest> _leaves = new();
    private readonly List<OutingRequest> _outings = new();
    private readonly List<BusinessTripRequest> _trips = new();
    // 取整口径是业务参数，系统不带默认值。这是测试夹具自己选的口径，用例要验别的口径就调 Rule()/OutingPolicy()/TripPolicy()
    public static readonly DurationPolicy FixturePolicy = new(0, 30, RoundingMode.Up, true);
    public static readonly LeaveRule FixtureRule = new(FixturePolicy, LeaveDurationBasis.ScheduledWorkdays);
    private readonly Dictionary<LeaveType, LeaveRule> _rules = new() { [LeaveType.Personal] = FixtureRule, [LeaveType.Sick] = FixtureRule, [LeaveType.Annual] = FixtureRule };
    private DurationPolicy? _outingPolicy = FixturePolicy;
    private DurationPolicy? _tripPolicy = FixturePolicy;
    private TimeSpan _split = TimeSpan.FromHours(12);
    private int _standard = 480;

    private CalculationScenario(Shift shift)
    {
        _shift = shift;
        _group = new AttendanceGroup(Guid.NewGuid(), null, "G", "G", WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) });
        // 判罚阶梯是业务参数，系统不带默认值。这里是测试夹具自己选的口径，用例要验别的阶梯就调 Ladder()
        _group.SetAbsenceLadder(30, 60, 30, 60);
    }

    public static CalculationScenario For(Shift shift) => new(shift);

    private bool _noShift;
    private bool _noGroup;
    /// <summary>排班行仍指向该组，但组已被删除（核算取不到口径）。</summary>
    public CalculationScenario NoGroup() { _noGroup = true; return this; }
    public CalculationScenario OnDate(DateOnly date) { _date = date; return this; }
    /// <summary>工作日但排班行未指定班次（组模式给了 null 班次）。</summary>
    public CalculationScenario NoShift() { _noShift = true; return this; }
    public CalculationScenario AsKind(DayKind kind) { _kind = kind; return this; }
    public CalculationScenario Ladder(int? lateGrace, int? lateStep, int? earlyGrace, int? earlyStep) { _group.SetAbsenceLadder(lateGrace, lateStep, earlyGrace, earlyStep); return this; }
    public CalculationScenario EarlyTolerance(int minutes) { _shift.SetEarlyLeaveTolerance(minutes); return this; }
    public CalculationScenario WithoutIssues() { _group.SetGenerateIssues(false); return this; }
    public CalculationScenario PresumedPresent() { _group.SetSettlementMode(SettlementMode.PresumedPresent); return this; }
    /// <summary>开启加班统计：班次从 <paramref name="startTime"/> 起算，三类日子同一取整、日上限、起步与取整容忍（倍率、补偿方式不参与核算）。</summary>
    public CalculationScenario Overtime(string startTime, int rounding, RoundingMode mode, int? dailyCap = null, int? minimum = null, int? tolerance = null)
    {
        _group.SetOvertimeRules(new[] { DayKindCategory.Workday, DayKindCategory.RestDay, DayKindCategory.PublicHoliday }
            .Select(c => new OvertimeRule(c, OvertimeCompensation.Pay, 1m, rounding, mode, dailyCap, minimum, tolerance)).ToList());
        _group.SetOvertimeEnabled(true);
        _shift.SetOvertimeStartTime(ParseSpan(startTime));
        return this;
    }
    private bool _noTemplate;
    /// <summary>非工作日取不到本组平时的班次（如循环排班的休息位）。</summary>
    public CalculationScenario NoOvertimeTemplate() { _noTemplate = true; return this; }
    public CalculationScenario HalfDaySplit(TimeSpan t) { _split = t; return this; }
    private bool _halfDayByWorkMinutes;
    public CalculationScenario HalfDayByWorkMinutes() { _halfDayByWorkMinutes = true; return this; }
    private bool _workByOuterPunches;
    private bool _workByOnePunch;
    private bool _wholeDayOvertime;
    /// <summary>开启「多段班缺中间卡时按首末卡计工时」。</summary>
    public CalculationScenario WorkByOuterPunches() { _workByOuterPunches = true; return this; }
    public CalculationScenario WorkByOnePunch() { _workByOnePunch = true; return this; }
    private bool _deductRaisedLeave;
    public CalculationScenario DeductRaisedLeave() { _deductRaisedLeave = true; return this; }
    public CalculationScenario WholeDayOvertime() { _wholeDayOvertime = true; return this; }
    public CalculationScenario StandardWorkday(int minutes) { _standard = minutes; return this; }
    public CalculationScenario OutingPolicy(DurationPolicy? p) { _outingPolicy = p; return this; }
    public CalculationScenario TripPolicy(DurationPolicy? p) { _tripPolicy = p; return this; }
    public CalculationScenario Rule(LeaveType type, LeaveRule? rule) { if (rule == null) _rules.Remove(type); else _rules[type] = rule; return this; }

    private IReadOnlySet<Guid>? _expiredMakeupPunchIds;
    /// <summary>标记这些打卡对应的补卡已超过核算截止，核算时应被剔除。</summary>
    public CalculationScenario ExpiredMakeupPunches(params Guid[] ids) { _expiredMakeupPunchIds = ids.ToHashSet(); return this; }

    private readonly List<MakeupRequest> _makeups = new();
    /// <summary>只登记一张补卡审批，不加打卡：打卡可能来自企微明细，用 Punch / Punches 另加。</summary>
    public CalculationScenario Makeup(string t, ImportedRequestStatus status = ImportedRequestStatus.Approved)
    {
        var m = new MakeupRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null).SetDetails(_date, null, null, Utc(t, _date));
        m.SetStatus(status);
        _makeups.Add(m);
        return this;
    }

    private IReadOnlySet<Guid>? _voidedPunchIds;
    private AttendanceIssueFlags? _excusal;
    /// <summary>这些打卡被 HR 作废，核算应把它们剔掉。</summary>
    public CalculationScenario VoidedPunches(params Guid[] ids) { _voidedPunchIds = ids.ToHashSet(); return this; }
    /// <summary>HR 判定当天豁免这些异常标志。</summary>
    public CalculationScenario Excuse(AttendanceIssueFlags flags) { _excusal = flags; return this; }

    private readonly Dictionary<Guid, PunchType> _makeupSides = new();
    private bool _scheduleConfirmed;
    /// <summary>补卡单生成的一张卡及其补卡类型（上 / 下班）。</summary>
    public CalculationScenario MakeupPunch(string t, PunchType side)
    {
        var id = Guid.NewGuid();
        Punch(t, id, PunchKind.Normal, PunchSource.Makeup);
        _makeupSides[id] = side;
        return this;
    }
    /// <summary>HR 确认过当天的排班是对的。</summary>
    public CalculationScenario ScheduleConfirmed() { _scheduleConfirmed = true; return this; }

    private bool _statedChosen;
    /// <summary>HR 在假勤对比里把场景里的请假都选了以企微时长为准。</summary>
    public CalculationScenario StatedChosen() { _statedChosen = true; return this; }
    private bool _hireDay;
    /// <summary>当天是入职日且开启了入职当天豁免。</summary>
    public CalculationScenario HireDay() { _hireDay = true; return this; }

    public CalculationScenario Punch(string t, PunchKind kind = PunchKind.Normal, PunchSource source = PunchSource.WeCom)
        => Punch(t, Guid.NewGuid(), kind, source);
    /// <summary>带指定 Id 的打卡，供需要按 Id 断言（如剔除超期补卡打卡）的用例使用。</summary>
    public CalculationScenario Punch(string t, Guid id, PunchKind kind = PunchKind.Normal, PunchSource source = PunchSource.WeCom)
    {
        _punches.Add(new PunchRecord(id, null, Emp, Utc(t, _date), source, kind, $"{Emp:N}|{t}|{_punches.Count}", null, null));
        return this;
    }
    public CalculationScenario Punches(params string[] times) { foreach (var t in times) Punch(t); return this; }

    /// <summary>企微明细里带上下班与失效 / 校准标记的一张卡。</summary>
    public CalculationScenario WeComPunch(string t, PunchType side, WeComPunchMark mark)
    {
        _punches.Add(new PunchRecord(Guid.NewGuid(), null, Emp, Utc(t, _date), PunchSource.WeCom, PunchKind.Normal, $"{Emp:N}|{t}|{_punches.Count}", null, null).SetWeComMarks(side, mark));
        return this;
    }

    /// <summary>连着上夜班的卡（`emp01` 7/14 的形态）：前一晚 19:40 上 → 当天 08:07 下，当晚 19:49 上 → 次日 08:16 下。</summary>
    public CalculationScenario NightShiftPunches()
        => WeComPunch("-1.19:40", PunchType.CheckIn, WeComPunchMark.None).WeComPunch("08:07", PunchType.CheckOut, WeComPunchMark.None)
            .WeComPunch("19:49", PunchType.CheckIn, WeComPunchMark.None).WeComPunch("1.08:16", PunchType.CheckOut, WeComPunchMark.None);

    public CalculationScenario Leave(string from, string to, LeaveType type = LeaveType.Personal, decimal statedHours = 1)
        => LeaveHourly(Utc(from, _date), Utc(to, _date), type, statedHours);
    public CalculationScenario LeaveHourly(DateTime fromUtc, DateTime toUtc, LeaveType type = LeaveType.Personal, decimal statedHours = 1)
    {
        var fromDate = LocalTime.ToLocalDate(fromUtc, Tz); var toDate = LocalTime.ToLocalDate(toUtc.AddMinutes(-1), Tz);
        _leaves.Add(new LeaveRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null)
            .SetDetails(type, null, RequestGranularity.Hourly, fromDate, toDate, null, null, fromUtc, toUtc, "x", statedHours, DurationUnit.Hours));
        return this;
    }
    public CalculationScenario LeaveHalfDay(DayPart part, LeaveType type = LeaveType.Personal) => LeaveHalfDay(_date, part, _date, part, type);
    public CalculationScenario LeaveHalfDay(DateOnly from, DayPart sp, DateOnly to, DayPart ep, LeaveType type = LeaveType.Personal)
    {
        _leaves.Add(new LeaveRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null)
            .SetDetails(type, null, RequestGranularity.HalfDay, from, to, sp, ep, null, null, "x", 1, DurationUnit.Days));
        return this;
    }
    public CalculationScenario Outing(string from, string to)
    {
        _outings.Add(new OutingRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null).SetDetails(_date, _date, Utc(from, _date), Utc(to, _date), null, "x", 1, DurationUnit.Hours));
        return this;
    }
    public CalculationScenario Trip(DayPart part) => Trip(_date, part, _date, part);
    public CalculationScenario TripWholeDay() => Trip(_date, DayPart.Morning, _date, DayPart.Afternoon);
    public CalculationScenario Trip(DateOnly from, DayPart sp, DateOnly to, DayPart ep)
    {
        _trips.Add(new BusinessTripRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null).SetDetails(from, to, sp, ep, null, "x", 1, DurationUnit.Days));
        return this;
    }

    public IReadOnlyList<LeaveRequest> Leaves => _leaves;
    public IReadOnlyList<OutingRequest> Outings => _outings;
    public IReadOnlyList<BusinessTripRequest> Trips => _trips;
    public IReadOnlyList<PunchRecord> PunchList => _punches;
    public AttendanceGroup Group => _group;
    public Shift Shift => _shift;

    public CalculationInput Build(bool shuffle = false)
    {
        var shiftForWindow = _kind == DayKind.ScheduledWorkday && !_noShift ? _shift : null;
        var (ws, we) = ScheduleGenerator.Window(_date, shiftForWindow, Tz, 4);
        var schedule = new EmployeeDaySchedule(Guid.NewGuid(), null, Emp, _date, new ScheduleDecision(_kind, _group.Id, shiftForWindow?.Id, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, ws, we));
        IReadOnlyList<T> Order<T>(List<T> list) => shuffle ? list.AsEnumerable().Reverse().ToList() : list;
        var makeupMinutes = MakeupMinutes.From(_makeups);
        var pairing = PunchPairingFacts.Resolve(_punches, new[] { (schedule, shiftForWindow) }, _makeupSides,
            p => _voidedPunchIds?.Contains(p.Id) == true || _expiredMakeupPunchIds?.Contains(p.Id) == true || MakeupMinutes.DropsAsUnapproved(makeupMinutes.Unapproved, p), Tz);
        return new CalculationInput(schedule, shiftForWindow, _noGroup ? null : _group, Order(_punches), Order(_leaves), Order(_outings), Order(_trips), _rules, _outingPolicy, _tripPolicy, _split, _standard, Tz, _expiredMakeupPunchIds, _voidedPunchIds, _excusal,
            ApprovedMakeupMinutes: makeupMinutes.Approved, UnapprovedMakeupMinutes: makeupMinutes.Unapproved,
            HireDayExempt: _hireDay, MakeupPunchSides: _makeupSides, ScheduleConfirmed: _scheduleConfirmed,
            StrayPunchIds: pairing.StrayPunchIds, CheckInOfCheckOut: pairing.CheckInOfCheckOut,
            StatedChosenLeaveIds: _statedChosen ? _leaves.Select(l => l.Id).ToHashSet() : null,
            OvertimeTemplateShift: _kind != DayKind.ScheduledWorkday && !_noTemplate ? _shift : null,
            HalfDayByWorkMinutes: _halfDayByWorkMinutes,
            MultiSegmentWorkByOuterPunches: _workByOuterPunches,
            SegmentWorkByOnePunch: _workByOnePunch,
            WholeDayOvertime: _wholeDayOvertime,
            DeductRaisedLeaveFromWork: _deductRaisedLeave);
    }

    public DayResult Run()
    {
        var input = Build();
        var result = AttendanceCalculator.Calculate(input);
        Invariants.Check(input, result);
        return result;
    }
}
