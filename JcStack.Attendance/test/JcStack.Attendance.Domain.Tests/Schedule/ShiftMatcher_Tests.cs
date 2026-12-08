using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ShiftMatcher_Tests
{
    private static readonly DateOnly D = new(2026, 7, 14);
    private static readonly DateTime Midnight = D.ToDateTime(TimeOnly.MinValue);

    private static readonly Shift D4 = Shift.CreateFixed(Guid.NewGuid(), null, "D4", "白班",
        new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(11, 40, 0)), new CheckInSegment(1, new TimeSpan(13, 10, 0), new TimeSpan(17, 30, 0)) }, 0, 0);
    private static readonly Shift N = Shift.CreateFixed(Guid.NewGuid(), null, "N", "晚班",
        new[] { new CheckInSegment(0, TimeSpan.FromHours(20), TimeSpan.FromHours(26)), new CheckInSegment(1, TimeSpan.FromHours(28), TimeSpan.FromHours(32)) }, 0, 0);

    private static readonly Dictionary<Guid, Shift> Shifts = new() { [D4.Id] = D4, [N.Id] = N };

    private static ShiftMatch Config(int dayFromHour = 4) => ShiftMatch.Create(new[]
    {
        new ShiftMatchCandidate(D4.Id, TimeSpan.FromHours(dayFromHour), TimeSpan.FromHours(14)),
        new ShiftMatchCandidate(N.Id, TimeSpan.FromHours(14), TimeSpan.FromHours(28))
    });

    private static DateTime At(int dayOffset, int h, int m) => Midnight.AddDays(dayOffset).AddHours(h).AddMinutes(m);
    private static DateTime Today(int h, int m) => At(0, h, m);

    /// <summary>全部没配上对的上班卡：走「取第一张落在候选时段里的上班卡」这条回落路径。</summary>
    private static MatchEvidence Punches(params DateTime[] t) => new(t.Select(x => new MatchCheckIn(x, false)).ToArray(), Array.Empty<MatchRequest>());
    private static MatchEvidence Reqs(params MatchRequest[] r) => new(Array.Empty<MatchCheckIn>(), r);

    public static TheoryData<string, int, int[][], bool> PunchRows => new()
    {
        { "M1", 4, new[] { new[] { 0, 7, 55 } }, true },
        { "M2", 4, new[] { new[] { 0, 19, 50 } }, false },
        { "M3", 4, new[] { new[] { 0, 10, 30 } }, true },
        { "M4", 4, new[] { new[] { 0, 7, 55 }, new[] { 0, 13, 25 } }, true },
        { "M5", 4, new[] { new[] { 0, 13, 5 } }, true },
        { "M6", 4, new[] { new[] { 1, 3, 50 } }, false },
        { "M8", 5, new[] { new[] { 0, 4, 30 }, new[] { 0, 7, 55 } }, true },
        { "X1", 4, new[] { new[] { 0, 7, 55 }, new[] { 0, 13, 5 }, new[] { 0, 19, 50 } }, true },
    };

    [Theory, MemberData(nameof(PunchRows))]
    public void Matches_By_First_CheckIn(string scenario, int dayFromHour, int[][] punches, bool expectDay)
    {
        var r = ShiftMatcher.Match(D, Config(dayFromHour), D4, Shifts, Punches(punches.Select(p => At(p[0], p[1], p[2])).ToArray()));
        r.ShiftId.ShouldBe(expectDay ? D4.Id : N.Id, scenario);
        r.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch, scenario);
    }

    /// <summary>定班次取第一张配上对、那对卡里没有企微失效卡的上班卡；没有这样的卡对时取第一张配上对的，范围内都没配上对时仍取第一张。</summary>
    public static TheoryData<string, (int Day, int H, int M, bool Paired, bool Invalid)[], bool, (int Day, int H, int M)> PairedRows => new()
    {
        { "M17", new[] { (0, 7, 31, false, false), (0, 19, 45, true, false), (1, 1, 20, true, false) }, false, (0, 19, 45) },
        { "M18", new[] { (0, 7, 31, false, false) }, true, (0, 7, 31) },
        { "M19", new[] { (0, 19, 45, false, false), (1, 1, 20, true, false) }, false, (1, 1, 20) },
        { "早上一对失效卡、晚上有效夜班", new[] { (0, 7, 43, true, true), (0, 19, 51, true, false), (1, 3, 55, true, false) }, false, (0, 19, 51) },
        { "整晚都是失效卡", new[] { (0, 19, 45, true, true), (1, 3, 55, true, true) }, false, (0, 19, 45) },
        { "全是失效卡对取第一对", new[] { (0, 7, 43, true, true), (0, 19, 51, true, true) }, true, (0, 7, 43) },
        { "失效卡对仍先于没配上对的卡", new[] { (0, 7, 43, true, true), (0, 19, 51, false, false) }, true, (0, 7, 43) },
    };

    [Theory, MemberData(nameof(PairedRows))]
    public void Matches_By_First_Paired_CheckIn(string scenario, (int Day, int H, int M, bool Paired, bool Invalid)[] checkIns, bool expectDay, (int Day, int H, int M) deciding)
    {
        var evidence = new MatchEvidence(checkIns.Select(c => new MatchCheckIn(At(c.Day, c.H, c.M), c.Paired, c.Invalid)).ToArray(), Array.Empty<MatchRequest>());

        var r = ShiftMatcher.Match(D, Config(), D4, Shifts, evidence);

        r.ShiftId.ShouldBe(expectDay ? D4.Id : N.Id, scenario);
        r.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch, scenario);
        r.MatchedCheckInLocal.ShouldBe(At(deciding.Day, deciding.H, deciding.M), scenario);
    }

    [Fact] public void Next_Day_Early_CheckIn_Belongs_To_The_Previous_Night_M7()
    {
        var night = new[] { Today(19, 50), At(1, 2, 5), At(1, 3, 55), At(1, 8, 5) };
        var nextDay = new[] { At(1, 3, 55), At(1, 7, 55), At(1, 13, 5) };
        var cfg = Config();

        var onD = ShiftMatcher.Match(D, cfg, D4, Shifts, Punches(night));
        onD.ShiftId.ShouldBe(N.Id);

        var onNext = ShiftMatcher.Match(D.AddDays(1), cfg, D4, Shifts, Punches(nextDay));
        onNext.ShiftId.ShouldBe(D4.Id);
        onNext.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
    }

    /// <summary>前一天晚班到今天 08:00 才结束：班内凌晨回来的那张上班卡（哪怕落在白班时段起点上）仍是前一晚的，不定今天的班次。</summary>
    [Fact] public void CheckIn_Inside_The_Previous_Night_Does_Not_Decide_Today()
    {
        var evidence = new MatchEvidence(new[] { new MatchCheckIn(Today(4, 0), true), new MatchCheckIn(Today(19, 55), true) }, Array.Empty<MatchRequest>(),
            new[] { new MatchCheckOut(Today(8, 5), Today(4, 0)), new MatchCheckOut(At(1, 2, 45), Today(19, 55)) });

        var r = ShiftMatcher.Match(D, Config(), D4, Shifts, evidence, previousShiftEndLocal: Today(8, 0));

        r.ShiftId.ShouldBe(N.Id);
        r.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        r.MatchedCheckInLocal.ShouldBe(Today(19, 55));
    }

    /// <summary>只有前一晚班内的那对卡：今天没有自己的卡，挂起，窗口让给前一晚。</summary>
    [Fact] public void Only_Previous_Night_Cards_Leave_Today_Pending()
    {
        var evidence = new MatchEvidence(new[] { new MatchCheckIn(Today(4, 0), true) }, Array.Empty<MatchRequest>(),
            new[] { new MatchCheckOut(Today(8, 5), Today(4, 0)) });

        ShiftMatcher.Match(D, Config(), D4, Shifts, evidence, previousShiftEndLocal: Today(8, 0)).DecidedBy.ShouldBe(ScheduleDecidedBy.MatchPending);
    }

    [Fact] public void R1_Hourly_Night_Request_Matches_Night()
        => Req(Reqs(new MatchRequest(Today(20, 0), At(1, 8, 0), D, D.AddDays(1)))).ShiftId.ShouldBe(N.Id);

    [Fact] public void R2_Whole_Day_Request_Uses_Default_Shift()
        => Req(Reqs(new MatchRequest(null, null, D, D))).ShiftId.ShouldBe(D4.Id);

    [Fact] public void R3_Timed_Request_Wins_Over_Whole_Day()
        => Req(Reqs(new MatchRequest(null, null, D, D), new MatchRequest(Today(20, 0), At(1, 8, 0), D, D.AddDays(1)))).ShiftId.ShouldBe(N.Id);

    [Fact] public void R4_Request_Outside_Windows_Is_Pending()
    {
        var r = ShiftMatcher.Match(D, Config(5), D4, Shifts, Reqs(new MatchRequest(Today(4, 15), Today(5, 0), D, D)));
        r.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchPending);
        r.ShiftId.ShouldBe(D4.Id);
    }

    [Fact] public void R5_Outing_Matches_By_Overlap_With_Segments()
        => Req(Reqs(new MatchRequest(Today(15, 0), Today(18, 0), D, D))).ShiftId.ShouldBe(D4.Id);

    [Fact] public void R9_Evening_Short_Leave_After_Multi_Day_Leave_Stays_Day_Shift()
    {
        var long_ = new MatchRequest(At(-4, 8, 0), Today(16, 30), D.AddDays(-4), D);
        var evening = new MatchRequest(Today(16, 30), Today(17, 30), D, D);
        Req(Reqs(long_, evening)).ShiftId.ShouldBe(D4.Id);
    }

    [Fact] public void Equal_Overlap_Goes_To_Earliest_Window()
    {
        // 窗口 [4h,14h) 的 D4 班段 8:00-9:00，窗口 [14h,28h) 的 N 班段 20:00-21:00，单据各压 60 分钟
        var a = Shift.CreateFixed(Guid.NewGuid(), null, "A", "甲", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(9)) }, 0, 0);
        var b = Shift.CreateFixed(Guid.NewGuid(), null, "B", "乙", new[] { new CheckInSegment(0, TimeSpan.FromHours(20), TimeSpan.FromHours(21)) }, 0, 0);
        var cfg = ShiftMatch.Create(new[]
        {
            new ShiftMatchCandidate(b.Id, TimeSpan.FromHours(14), TimeSpan.FromHours(28)),
            new ShiftMatchCandidate(a.Id, TimeSpan.FromHours(4), TimeSpan.FromHours(14))
        });
        var shifts = new Dictionary<Guid, Shift> { [a.Id] = a, [b.Id] = b };
        var both = Reqs(new MatchRequest(Today(8, 0), Today(9, 0), D, D), new MatchRequest(Today(20, 0), Today(21, 0), D, D));

        var r = ShiftMatcher.Match(D, cfg, a, shifts, both);

        r.ShiftId.ShouldBe(a.Id);
        r.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByRequest);
    }

    [Fact] public void R7_Multi_Day_Request_Covers_Default_Shift_On_Middle_Day()
    {
        var r = Req(Reqs(new MatchRequest(At(-1, 8, 0), At(1, 17, 30), D.AddDays(-1), D.AddDays(1))));
        r.ShiftId.ShouldBe(D4.Id);
    }

    /// <summary>连续请假从上班后几分钟开始，白班只被压住九成多，中班、晚班却被压满：跨天长假先判，定默认班次；夜班请假不压白班班段，仍按比例定晚班。</summary>
    [Theory]
    [InlineData("R11", 8, 30, 1, 17, 30, true)]
    [InlineData("R12", 20, 0, 1, 6, 0, false)]
    public void Multi_Day_Leave_Covering_Default_Shift_Decides_Default_Shift(string scenario, int fromH, int fromM, int toDay, int toH, int toM, bool expectDay)
    {
        var mid = Shift.CreateFixed(Guid.NewGuid(), null, "M", "中班", new[] { new CheckInSegment(0, TimeSpan.FromHours(16), TimeSpan.FromHours(24)) }, 0, 0);
        var cfg = ShiftMatch.Create(new[]
        {
            new ShiftMatchCandidate(D4.Id, new TimeSpan(4, 30, 0), TimeSpan.FromHours(14)),
            new ShiftMatchCandidate(mid.Id, TimeSpan.FromHours(14), TimeSpan.FromHours(18)),
            new ShiftMatchCandidate(N.Id, TimeSpan.FromHours(18), new TimeSpan(28, 30, 0))
        });
        var shifts = new Dictionary<Guid, Shift> { [D4.Id] = D4, [mid.Id] = mid, [N.Id] = N };
        var leave = new MatchRequest(Today(fromH, fromM), At(toDay, toH, toM), D, D.AddDays(toDay));

        var r = ShiftMatcher.Match(D, cfg, D4, shifts, Reqs(leave));

        r.ShiftId.ShouldBe(expectDay ? D4.Id : N.Id, scenario);
        r.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByRequest, scenario);
    }

    [Fact] public void R8_Night_Request_Does_Not_Make_Next_Day_A_Day_Shift()
    {
        var night = new MatchRequest(Today(20, 0), At(1, 8, 0), D, D.AddDays(1));
        ShiftMatcher.Match(D, Config(), D4, Shifts, Reqs(night)).ShiftId.ShouldBe(N.Id);
        ShiftMatcher.Match(D.AddDays(1), Config(), D4, Shifts, Reqs(night)).DecidedBy.ShouldBe(ScheduleDecidedBy.MatchPending);
    }

    /// <summary>核算按天剔除截止外的单据，匹配也只在被剔的那几天不认它，否则单据先定下班次、核算再当它不存在。</summary>
    [Theory]
    [InlineData("whole-day trip cut on D", false, 0, true)]
    [InlineData("whole-day trip cut on D+1", false, 1, false)]
    [InlineData("night leave cut on D", true, 0, true)]
    [InlineData("night leave cut on D+1", true, 1, false)]
    public void Request_Is_Ignored_Only_On_Days_It_Was_Cut_Off(string scenario, bool timed, int cutOffset, bool expectPending)
    {
        var cut = new HashSet<DateOnly> { D.AddDays(cutOffset) };
        var request = timed
            ? new MatchRequest(Today(20, 0), At(1, 8, 0), D, D.AddDays(1), cut)
            : new MatchRequest(null, null, D.AddDays(-1), D.AddDays(1), cut);

        var r = ShiftMatcher.Match(D, Config(), D4, Shifts, Reqs(request));

        r.DecidedBy.ShouldBe(expectPending ? ScheduleDecidedBy.MatchPending : ScheduleDecidedBy.MatchedByRequest, scenario);
    }

    private static ShiftMatchResult Req(MatchEvidence e)
    {
        var r = ShiftMatcher.Match(D, Config(), D4, Shifts, e);
        r.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByRequest);
        r.MatchedCheckInLocal.ShouldBeNull();
        return r;
    }

    [Fact] public void Punch_Wins_Over_Request_R6()
    {
        var e = new MatchEvidence(new[] { new MatchCheckIn(Today(7, 55), true) }, new[] { new MatchRequest(Today(20, 0), At(1, 8, 0), D, D) });
        var r = ShiftMatcher.Match(D, Config(), D4, Shifts, e);
        r.ShiftId.ShouldBe(D4.Id);
        r.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
    }

    [Fact] public void Nothing_Is_Pending_P1()
    {
        var r = ShiftMatcher.Match(D, Config(), D4, Shifts, MatchEvidence.Empty);
        r.ShiftId.ShouldBe(D4.Id);
        r.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchPending);
        r.MatchedCheckInLocal.ShouldBeNull();
    }

    /// <summary>定下班次的那张上班卡要随结果带出：相邻日裁剪窗口时据它把这张卡留在本日，不被前一日抢走。</summary>
    [Fact] public void Matched_By_Punch_Carries_The_Deciding_CheckIn()
    {
        // 4:30 早于白班时段 5:00，不参与匹配；定班次的是 7:55 那张
        var r = ShiftMatcher.Match(D, Config(5), D4, Shifts, Punches(Today(13, 5), Today(4, 30), Today(7, 55)));
        r.DecidedBy.ShouldBe(ScheduleDecidedBy.MatchedByPunch);
        r.MatchedCheckInLocal.ShouldBe(Today(7, 55));
    }

    [Fact] public void Boundary_Is_Left_Closed()
    {
        ShiftMatcher.Match(D, Config(), D4, Shifts, Punches(Today(14, 0))).ShiftId.ShouldBe(N.Id);
        ShiftMatcher.Match(D, Config(), D4, Shifts, Punches(Today(13, 59))).ShiftId.ShouldBe(D4.Id);
    }

    [Fact] public void Same_Minute_CheckIns_Are_Order_Independent()
    {
        var a = ShiftMatcher.Match(D, Config(), D4, Shifts, Punches(Today(7, 55), Today(7, 55), Today(19, 50)));
        var b = ShiftMatcher.Match(D, Config(), D4, Shifts, Punches(Today(19, 50), Today(7, 55), Today(7, 55)));
        a.ShouldBe(b);
    }
}
