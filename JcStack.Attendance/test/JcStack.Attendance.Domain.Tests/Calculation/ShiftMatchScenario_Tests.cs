using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>排班生成（按首张上班卡 / 单据匹配班次）串到日核算：场景编号对应匹配设计的全场景表。</summary>
public class ShiftMatchScenario_Tests
{
    private static readonly DateOnly Tue = new(2026, 7, 14);
    private static readonly Shift D4 = Shift.CreateFixed(Guid.NewGuid(), null, "D4", "白班",
        new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(11, 40, 0)), new CheckInSegment(1, new TimeSpan(13, 10, 0), new TimeSpan(17, 30, 0)) }, 0, 0);
    private static readonly Shift N = Shift.CreateFixed(Guid.NewGuid(), null, "N", "晚班",
        new[] { new CheckInSegment(0, TimeSpan.FromHours(20), TimeSpan.FromHours(26)), new CheckInSegment(1, TimeSpan.FromHours(28), TimeSpan.FromHours(32)) }, 0, 0);
    private static readonly OvertimeRule[] Rules =
    {
        new(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null),
        new(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null),
        new(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null)
    };

    private sealed record Case(List<PunchRecord> Punches, Dictionary<Guid, PunchType> ExtraSides, List<LeaveRequest> Leaves, List<OutingRequest> Outings, List<BusinessTripRequest> Trips)
    {
        public Case() : this(new(), new(), new(), new(), new()) { }
    }

    private static AttendanceGroup Group(int dayFromHour = 4, int nightFromHour = 14)
    {
        var g = new AttendanceGroup(Guid.NewGuid(), null, "G" + Guid.NewGuid().ToString("N")[..6], "组", WorkPattern.Weekly(D4.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }), Rules);
        g.SetShiftMatch(ShiftMatch.Create(new[]
        {
            new ShiftMatchCandidate(D4.Id, TimeSpan.FromHours(dayFromHour), TimeSpan.FromHours(nightFromHour)),
            new ShiftMatchCandidate(N.Id, TimeSpan.FromHours(nightFromHour), TimeSpan.FromHours(28))
        }));
        return g;
    }

    /// <summary>"07:55上 11:42下 1.03:55上"：前缀 1. / -1. 为次日 / 前一天；上 / 下 为企微类型，无后缀为无类型；类型后再跟 失 / 校 为企微失效 / 校准。</summary>
    private static Case Punches(string spec)
    {
        var c = new Case();
        foreach (var token in spec.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var dot = token.IndexOf('.');
            var at = token[..(dot + 6)];
            var side = token[(dot + 6)..];
            var mark = side.EndsWith('失') ? WeComPunchMark.Invalid : side.EndsWith('校') ? WeComPunchMark.Calibrated : WeComPunchMark.None;
            var p = new PunchRecord(Guid.NewGuid(), null, Emp, Utc(at, Tue), PunchSource.WeCom, PunchKind.Normal, $"{Emp:N}|{token}", null, null);
            if (side != "") p.SetWeComMarks(side[0] == '上' ? PunchType.CheckIn : PunchType.CheckOut, mark);
            c.Punches.Add(p);
        }
        return c;
    }

    private static Case WithLeaveHourly(Case c, DateOnly date, string from, string to, DateOnly? fromDate = null, DateOnly? toDate = null)
    {
        var f = Utc(from, date); var t = Utc(to, date);
        c.Leaves.Add(new LeaveRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null).SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly,
            fromDate ?? LocalTime.ToLocalDate(f, Tz), toDate ?? LocalTime.ToLocalDate(t.AddMinutes(-1), Tz), null, null, f, t, "x", 1, DurationUnit.Hours));
        return c;
    }

    private static Case WithLeaveWholeDay(Case c)
    {
        c.Leaves.Add(new LeaveRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null).SetDetails(LeaveType.Annual, null, RequestGranularity.HalfDay,
            Tue, Tue, DayPart.Morning, DayPart.Afternoon, null, null, "x", 1, DurationUnit.Days));
        return c;
    }

    /// <summary>与 <see cref="ShiftMatchEvidenceLoader"/> 同一取卡范围：D−1 到 D+3（本地日期）。</summary>
    private static MatchEvidence EvidenceFor(Case c, DateOnly date)
        => MatchEvidence.From(c.Punches.Where(p => LocalTime.ToLocalDate(p.PunchTimeUtc, Tz) >= date.AddDays(-1) && LocalTime.ToLocalDate(p.PunchTimeUtc, Tz) <= date.AddDays(3)).ToList(),
            c.ExtraSides, _ => false, c.Leaves, c.Outings, c.Trips, Tz);

    private static ScheduleInput ScheduleInputOf(AttendanceGroup group, DateOnly date, MatchEvidence evidence)
        => new(Emp, date,
            new[] { new EmployeeAssignment(Guid.NewGuid(), null, Emp, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null, null) },
            null, new List<ScheduleOverride>(), new List<ScheduleOverride>(),
            new Dictionary<Guid, AttendanceGroup> { [group.Id] = group }, new Dictionary<Guid, Shift> { [D4.Id] = D4, [N.Id] = N },
            new Dictionary<string, HolidayCalendar>(), null, Tz, 4, evidence);

    /// <summary>生成排班 → 造日排班实体 → 核算。判罚阶梯与容忍度都不配，迟到按原始分钟。</summary>
    private static (DayResult Result, EmployeeDaySchedule Schedule) Run(Case c, AttendanceGroup? group = null, DateOnly? day = null, CorrectionEffects? effects = null)
    {
        group ??= Group();
        var date = day ?? Tue;
        var decision = ScheduleGenerator.Resolve(ScheduleInputOf(group, date, EvidenceFor(c, date)))!;
        var schedule = new EmployeeDaySchedule(Guid.NewGuid(), null, Emp, date, decision);
        var shift = decision.ShiftId is { } id ? (id == D4.Id ? D4 : N) : null;
        var sides = c.ExtraSides;
        var pairing = PunchPairingFacts.Resolve(c.Punches, new[] { (schedule, shift) }, sides, _ => false, Tz);
        var rules = new Dictionary<LeaveType, LeaveRule> { [LeaveType.Personal] = FixtureRule, [LeaveType.Annual] = FixtureRule };
        var input = new CalculationInput(schedule, shift, group, c.Punches, c.Leaves, c.Outings, c.Trips, rules, FixturePolicy, FixturePolicy, TimeSpan.FromHours(12), 480, Tz,
            MakeupPunchSides: sides, ScheduleConfirmed: effects?.IsScheduleConfirmed(date, decision.ShiftId) ?? false,
            StrayPunchIds: pairing.StrayPunchIds, CheckInOfCheckOut: pairing.CheckInOfCheckOut);
        var result = AttendanceCalculator.Calculate(input);
        return (result, schedule);
    }

    private static void ShouldBeClean(DayResult r)
    {
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        r.Figures.LateMinutes.ShouldBe(0);
        r.Figures.EarlyLeaveMinutes.ShouldBe(0);
        r.Figures.AbsentMinutes.ShouldBe(0);
    }

    [Theory]
    [InlineData("M1")]
    [InlineData("M2")]
    [InlineData("M3")]
    [InlineData("M4")]
    [InlineData("M5")]
    [InlineData("M6")]
    [InlineData("R1")]
    [InlineData("R2")]
    [InlineData("R6")]
    [InlineData("R7")]
    [InlineData("R9")]
    [InlineData("R11")]
    public void Matched_Days_Are_Judged_By_The_Matched_Shift(string id)
    {
        switch (id)
        {
            case "M1":
                { var (r, s) = Run(Punches("07:55上 11:42下 13:05上 17:35下")); s.ShiftId.ShouldBe(D4.Id); ShouldBeClean(r); break; }
            case "M2":
                { var (r, s) = Run(Punches("19:50上 1.02:05下 1.03:55上 1.08:05下")); s.ShiftId.ShouldBe(N.Id); ShouldBeClean(r); break; }
            case "M3":
                { var (r, _) = Run(Punches("10:30上 11:42下 13:05上 17:30下")); r.Figures.LateMinutes.ShouldBe(150); break; }
            case "M4":
                { var (r, _) = Run(Punches("07:55上 11:42下 13:25上 17:35下")); r.Figures.LateMinutes.ShouldBe(15); break; }
            case "M5":
                { var (r, _) = Run(Punches("11:42下 13:05上 17:35下")); r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckIn).ShouldBeTrue(); r.Figures.LateMinutes.ShouldBe(0); break; }
            case "M6":
                { var (r, s) = Run(Punches("1.02:05下 1.03:50上 1.08:02下")); s.ShiftId.ShouldBe(N.Id); r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckIn).ShouldBeTrue(); break; }
            case "R1":
                { var (r, s) = Run(WithLeaveHourly(new Case(), Tue, "20:00", "1.08:00")); s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByRequest); s.ShiftId.ShouldBe(N.Id); r.Figures.LeaveMinutes.ShouldBe(600); r.Figures.AbsentMinutes.ShouldBe(0); break; }
            case "R2":
                { var (r, s) = Run(WithLeaveWholeDay(new Case())); s.ShiftId.ShouldBe(D4.Id); r.Figures.LeaveMinutes.ShouldBe(480); r.Figures.LeaveMinutes.ShouldBe(r.Figures.ScheduledMinutes); r.Figures.AbsentMinutes.ShouldBe(0); break; }
            case "R6":
                { var (r, s) = Run(WithLeaveHourly(Punches("07:55上 11:42下"), Tue, "13:10", "17:30")); s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch); r.Figures.EarlyLeaveMinutes.ShouldBe(0); r.Figures.LeaveMinutes.ShouldBeGreaterThan(0); break; }
            case "R7":
                {
                    var (r, s) = Run(WithLeaveHourly(new Case(), Tue.AddDays(-1), "08:00", "2.17:30", Tue.AddDays(-1), Tue.AddDays(1)));
                    s.ShiftId.ShouldBe(D4.Id); s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByRequest); r.Figures.AbsentMinutes.ShouldBe(0); r.Figures.LeaveMinutes.ShouldBe(r.Figures.ScheduledMinutes); break;
                }
            case "R9":
                {
                    var c = WithLeaveHourly(new Case(), Tue.AddDays(-4), "08:00", "4.16:30");
                    var (r, s) = Run(WithLeaveHourly(c, Tue, "16:30", "17:30"));
                    s.ShiftId.ShouldBe(D4.Id); s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByRequest); r.Figures.AbsentMinutes.ShouldBe(0); break;
                }
            case "R11":
                {
                    var (r, s) = Run(WithLeaveHourly(new Case(), Tue, "08:30", "1.17:30", Tue, Tue.AddDays(1)));
                    s.ShiftId.ShouldBe(D4.Id); s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByRequest); r.Figures.LeaveMinutes.ShouldBe(r.Figures.ScheduledMinutes - 30); r.Figures.AbsentMinutes.ShouldBe(30); break;
                }
            default: throw new ArgumentException(id);
        }
    }

    /// <summary>早上一张孤立上班卡、晚上完整晚班：按配上对的 19:45 定晚班，07:31 是游离卡，不判迟到、不缺卡、不判班次不符。
    /// 这里的晚班第一段到 02:00，00:00 下班照常算早退，与匹配无关，不在此断言。</summary>
    [Fact]
    public void Lone_Morning_CheckIn_Before_A_Full_Night_Shift_Is_Night_M17()
    {
        var (r, s) = Run(Punches("07:31上 19:45上 1.00:00下 1.01:20上 1.08:00下"));

        s.ShiftId.ShouldBe(N.Id);
        s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        r.Figures.LateMinutes.ShouldBe(0);
        (r.Figures.IssueFlags & (AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut | AttendanceIssueFlags.ShiftMismatch | AttendanceIssueFlags.Late))
            .ShouldBe(AttendanceIssueFlags.None);
    }

    /// <summary>只有一张早上上班卡、没有可配的下班卡：仍按它定白班，判缺下班卡。</summary>
    [Fact]
    public void Only_A_Morning_CheckIn_Stays_Day_And_Misses_CheckOut_M18()
    {
        var (r, s) = Run(Punches("07:31上"));

        s.ShiftId.ShouldBe(D4.Id);
        s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckOut).ShouldBeTrue();
    }

    /// <summary>晚班第一张上班卡后漏打下班卡：19:45 没配上对，由配上对的第二段上班卡定晚班；第一段照常判缺下班卡。
    /// 这里的晚班第一段到 02:00，第二段上班卡取 03:55 落在第二段，避免被当成第一段的下班卡。</summary>
    [Fact]
    public void Forgotten_First_Night_Checkout_Is_Still_Night_M19()
    {
        var c = Punches("19:45上 1.03:55上 1.08:00下");
        var decision = ScheduleGenerator.Resolve(ScheduleInputOf(Group(), Tue, EvidenceFor(c, Tue)))!;

        var (r, s) = Run(c);

        decision.MatchedCheckInUtc.ShouldBe(Utc("1.03:55", Tue));
        s.ShiftId.ShouldBe(N.Id);
        s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckOut).ShouldBeTrue();
        r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();
    }

    /// <summary>早上误打的两张卡被企微标失效又配成一对、晚上来上整个夜班：按不含失效卡的卡对定夜班，不判班次不符。
    /// 没有不含失效卡的卡对时照旧按第一对：整晚卡都被标失效的夜班仍是夜班，早晚都是失效卡对时仍按早上那对定白班、判班次不符。</summary>
    [Theory]
    [InlineData("早上一对失效卡、晚上有效夜班", "07:43上失 09:02下失 19:51上 1.02:05下 1.03:55上 1.08:05下", true, false)]
    [InlineData("早上一对失效卡、晚上校准夜班", "07:43上失 09:02下失 19:51上 1.02:05下校 1.03:55上 1.08:05下", true, false)]
    [InlineData("整晚都是失效卡", "19:50上失 1.02:05下失 1.03:55上失 1.08:05下失", true, false)]
    [InlineData("早晚都是失效卡对", "07:43上失 09:02下失 19:51上失 1.02:05下失 1.03:55上失 1.08:05下失", false, true)]
    public void Pairs_Without_WeCom_Invalid_Cards_Decide_First(string scenario, string punches, bool expectNight, bool expectMismatch)
    {
        var (r, s) = Run(Punches(punches));

        s.ShiftId.ShouldBe(expectNight ? N.Id : D4.Id, scenario);
        s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch, scenario);
        r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBe(expectMismatch, scenario);
    }

    // 没有能定班的上班卡也不再挂起全 0：一张卡都没有（含只有没类型的卡、只有前一晚请假）按默认班次判旷工，
    // 只打了下班卡按默认班次判、记缺上班卡
    [Theory]
    [InlineData("P1", ScheduleDecidedBy.MatchPending, AttendanceIssueFlags.Absent)]
    [InlineData("M16", ScheduleDecidedBy.MatchPending, AttendanceIssueFlags.Absent)]
    [InlineData("R8", ScheduleDecidedBy.MatchPending, AttendanceIssueFlags.Absent)]
    [InlineData("M9", ScheduleDecidedBy.MatchedByDefault, AttendanceIssueFlags.MissingCheckIn)]
    public void Days_Without_A_Usable_Check_In_Are_Judged_On_The_Default_Shift(string id, ScheduleDecidedBy decidedBy, AttendanceIssueFlags flag)
    {
        Case c;
        var day = Tue;
        switch (id)
        {
            case "P1": c = new Case(); break;
            case "M9": c = Punches("11:42下 17:35下"); break;
            case "M16":
                c = new Case();
                c.Punches.Add(new PunchRecord(Guid.NewGuid(), null, Emp, Utc("19:50", Tue), PunchSource.Makeup, PunchKind.Normal, "hr-added", null, null));
                break;
            case "R8":
                c = WithLeaveHourly(new Case(), Tue, "20:00", "1.08:00");
                day = Tue.AddDays(1);
                break;
            default: throw new ArgumentException(id);
        }

        var (r, s) = Run(c, day: day);

        (s.ShiftId, s.DecidedBy).ShouldBe((D4.Id, decidedBy));
        r.Figures.IssueFlags.HasFlag(flag).ShouldBeTrue();
    }

    // 前一晚夜班次日早上的下班卡与前一晚的上班卡配成了对，不是这天的卡：不能凭它把这天当成「来过、只缺上班卡」
    [Fact]
    public void Previous_Night_Trailing_Check_Out_Is_Not_This_Days_Punch()
        => Run(Punches("-1.19:55上 07:58下")).Schedule.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchPending);

    [Fact]
    public void Hr_Added_Check_In_Side_Matches_And_Is_Judged_M15()
    {
        var c = Punches("1.08:05下");
        var added = new PunchRecord(Guid.NewGuid(), null, Emp, Utc("19:50", Tue), PunchSource.Makeup, PunchKind.Normal, "hr-added", null, null);
        c.Punches.Add(added);
        c.ExtraSides[added.Id] = PunchType.CheckIn;

        var (r, s) = Run(c);

        s.ShiftId.ShouldBe(N.Id);
        s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();
    }

    [Fact]
    public void Misconfigured_Windows_Fall_Back_To_ShiftMismatch_X3()
    {
        var (r, s) = Run(Punches("19:50上 1.02:05下 1.03:55上 1.08:05下"), Group(4, 20));

        s.ShiftId.ShouldBe(D4.Id);
        s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeTrue();
    }

    [Fact]
    public void ConfirmSchedule_Stops_Applying_When_The_Match_Changes_X4()
    {
        var confirmations = new Dictionary<DateOnly, Guid?> { [Tue] = D4.Id };
        var effects = new CorrectionEffects(new HashSet<Guid>(), new Dictionary<DateOnly, DayExcusal>(), new HashSet<Guid>(), confirmations, new Dictionary<Guid, PunchType>());
        var nightPunches = "19:50上 1.02:05下 1.03:55上 1.08:05下";
        var asDay = Group(4, 20);

        var confirmed = Run(Punches(nightPunches), asDay, effects: effects);
        confirmed.Result.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();

        var matchedNight = Run(Punches(nightPunches), effects: effects);
        matchedNight.Schedule.ShiftId.ShouldBe(N.Id);
        effects.IsScheduleConfirmed(Tue, matchedNight.Schedule.ShiftId).ShouldBeFalse();
        ShouldBeClean(matchedNight.Result);
    }

    [Fact]
    public void Boundary_Before_Afternoon_CheckIn_Matches_Night_X5()
    {
        var (r, s) = Run(Punches("11:42下 13:05上 17:35下"), Group(4, 13));

        s.ShiftId.ShouldBe(N.Id);
        s.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        r.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeTrue();
    }
}
