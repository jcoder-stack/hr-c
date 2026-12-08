using System;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>
/// 排的班与实际打卡对不上，当天按错班算的判罚挂起：被挑作上班卡的卡自己记的是下班（或反过来）且它配上了对；
/// 或某段没挑到上班卡、挑中的下班卡配的上班卡在本段期望时段中点之后、且这对卡跨不跨零点与排的班相反（中班）。没配上对的游离卡不拿来判，企微失效卡配上了对照样算。
/// </summary>
public class AttendanceCalculator_ShiftMismatch_Tests
{
    private static CalculationScenario WhiteShiftWithNightPunches() => For(FX2()).NightShiftPunches();

    /// <summary>"-1.19:51上 08:07下 08:37上失 17:29补上"：前缀 -1. / 1. 为前一天 / 次日；失 = 企微失效，校 = 企微校准；补上 / 补下 = 补卡单生成的卡及其补卡类型。</summary>
    private static CalculationScenario With(Shift shift, string punches)
    {
        var scenario = For(shift);
        foreach (var token in punches.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var dot = token.IndexOf('.');
            var at = token[..(dot + 6)];
            var rest = token[(dot + 6)..];
            if (rest.StartsWith('补')) { scenario.MakeupPunch(at, rest[1] == '上' ? PunchType.CheckIn : PunchType.CheckOut); continue; }
            var mark = rest.Length > 1 ? (rest[1] == '失' ? WeComPunchMark.Invalid : WeComPunchMark.Calibrated) : WeComPunchMark.None;
            scenario.WeComPunch(at, rest[0] == '上' ? PunchType.CheckIn : PunchType.CheckOut, mark);
        }
        return scenario;
    }

    /// <summary>打卡窗口按白班实际配置的 04:00 至次日 04:00：跨零点下班的卡才落得进当天。</summary>
    private static Shift ShiftOf(string code)
        => (code switch { "FX2" => FX2(), "FX4" => FX4(), "FLR" => FLR(), _ => throw new ArgumentException(code) }).SetPunchWindow(TimeSpan.FromHours(4), TimeSpan.FromHours(28));

    [Theory]
    [InlineData("emp01 7/14：排白班连着上夜班，挑中的反向卡都配上了对", "FX2", "-1.02:10下 -1.03:31上 -1.19:51上 02:11下 03:48上 08:07下 19:49上 1.02:06下 1.03:23上 1.08:16下", true)]
    [InlineData("白班正常", "FX2", "08:00上 17:30下", false)]
    [InlineData("单段白班打了午休卡：下班卡配的上班卡在中点之后，但这段已有上班卡", "FX2", "08:00上 12:00下 13:00上 17:30下", false)]
    [InlineData("emp02 8/31：下班后又打一张上班卡，被挑作下班卡但没配上对", "FLR", "08:41上 19:01下 19:28上", false)]
    [InlineData("emp15 8/20：失效的下班卡被挑作上班卡，但它没配上对", "FX2", "07:54下失 08:00上校 20:01下", false)]
    [InlineData("整晚夜班的卡都被企微标了失效，照样配成对", "FX2", "-1.19:44上失 00:02下失 01:30上失 08:02下失", true)]
    [InlineData("emp04a 7/31：补卡类型填成上班，时刻在下班一侧", "FLR", "08:37上失 17:29补上", false)]
    [InlineData("补卡的类型参与配对：晚上的上班卡与次日补的下班卡配成对", "FX2", "19:49上 1.08:16补下", true)]
    [InlineData("排白打夜，晚上的上班卡是补的：补卡类型与时刻相反，但配上了对", "FX2", "19:40补上 1.08:07下", true)]
    [InlineData("晚上只有一张上班卡，没配上对", "FX2", "19:49上", false)]
    [InlineData("emp25 8/12：排四段白班，15:57 上 → 次日 02:04 下", "FX4", "15:57上 1.02:04下", true)]
    public void Shift_mismatch_follows_paired_punches(string scenario, string shift, string punches, bool expected)
        => With(ShiftOf(shift), punches).Run().Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBe(expected, scenario);

    /// <summary>挑中的反向卡没配上对就不判不符、照常判罚；漏了一端的真夜班也是这个形态，所以要提示 HR。配上了对的已判不符，不另提示。</summary>
    [Theory]
    [InlineData("emp02 8/31：下班后又打一张上班卡，被挑作下班卡但没配上对", "FLR", "08:41上 19:01下 19:28上", true)]
    [InlineData("排白打夜漏了次日下班卡：晚上只剩一张上班卡", "FX2", "19:49上", true)]
    [InlineData("emp01 7/14：挑中的反向卡都配上了对，已判不符", "FX2", "-1.02:10下 -1.03:31上 -1.19:51上 02:11下 03:48上 08:07下 19:49上 1.02:06下 1.03:23上 1.08:16下", false)]
    [InlineData("白班正常", "FX2", "08:00上 17:30下", false)]
    public void Unpaired_reversed_punch_is_not_a_mismatch_but_is_flagged(string scenario, string shift, string punches, bool warned)
    {
        var result = With(ShiftOf(shift), punches).Run();

        result.Warnings.Any(w => w.Code == WarningCodes.ReversedPunchUnpaired).ShouldBe(warned, scenario);
        if (warned) result.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse(scenario);
    }

    [Fact]
    public void Makeup_typed_against_its_time_still_counts_by_position_and_is_flagged()
    {
        var result = With(ShiftOf("FLR"), "08:37上失 17:29补上").Run();

        result.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckOut).ShouldBeFalse();
        result.Segments.ShouldHaveSingleItem().CheckOutUtc.ShouldBe(Utc("17:29"));
        result.Warnings.ShouldContain(w => w.Code == WarningCodes.MakeupSideMismatch);
    }

    /// <summary>午休空档里的卡按位置分不清是上午下班还是下午上班，由它的上下班类型定；挨着的那一侧正好空着才让过去，空出来的一侧照常记缺卡。</summary>
    [Theory]
    [InlineData("emp23 10/5：12:37 下班卡过了午休中点、下午上班卡空着", "08:00上 12:37下 17:30补下", 0, 1, AttendanceIssueFlags.MissingCheckIn)]
    [InlineData("午休提前回来：12:30 上班卡在中点前、上午下班卡空着", "08:00上 12:30上 17:30下", 1, 0, AttendanceIssueFlags.MissingCheckOut)]
    public void Gap_punch_goes_to_the_side_it_was_recorded_as(string scenario, string punches, int segmentOfGapPunch, int segmentMissingAPunch, AttendanceIssueFlags missing)
    {
        var result = With(ShiftOf("FX4"), punches).Run();
        var gapPunch = Utc(punches.Split(' ')[1][..5]);

        result.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse(scenario);
        result.Figures.IssueFlags.HasFlag(missing).ShouldBeTrue(scenario);
        var holder = result.Segments.Single(s => s.Index == segmentOfGapPunch);
        (segmentOfGapPunch == 0 ? holder.CheckOutUtc : holder.CheckInUtc).ShouldBe(gapPunch, scenario);
        var other = result.Segments.Single(s => s.Index == segmentMissingAPunch);
        (segmentMissingAPunch == 0 ? other.CheckOutUtc : other.CheckInUtc).ShouldBeNull(scenario);
    }

    /// <summary>落在班段里的卡位置本身就说明问题，类型反了仍按排错班判；只有午休空档里的卡按类型让。</summary>
    [Fact]
    public void Reversed_punch_inside_a_segment_is_still_a_mismatch()
        => With(ShiftOf("FX4"), "08:00上 14:00下 17:30下").Run().Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeTrue();

    [Fact]
    public void Late_arrival_after_the_midpoint_is_a_missing_check_in_not_a_wrong_shift()
    {
        var result = With(ShiftOf("FX2"), "13:00上 17:30下").Run();

        result.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();
        result.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckIn).ShouldBeTrue();
    }

    [Fact]
    public void Late_start_mismatch_suspends_the_absence()
    {
        var result = With(ShiftOf("FX4"), "15:57上 1.02:04下").Run();

        result.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.ShiftMismatch);
        result.Figures.AbsentMinutes.ShouldBe(0);
        result.RawFigures!.AbsentMinutes.ShouldBeGreaterThan(0);
        result.RawFigures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckIn).ShouldBeTrue();
    }

    [Fact]
    public void Punches_without_a_side_are_not_judged()
        => For(FX2()).Punches("08:07", "19:49").Run().Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();

    [Fact]
    public void Free_shift_is_never_mismatch()
        => For(FREE()).WeComPunch("08:00", PunchType.CheckIn, WeComPunchMark.None).WeComPunch("17:30", PunchType.CheckIn, WeComPunchMark.None).Run()
            .Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();

    [Fact]
    public void Fixed_two_segments_single_lunch_punch_is_not_mismatch()
        => For(FX4()).WeComPunch("08:00", PunchType.CheckIn, WeComPunchMark.None).WeComPunch("12:30", PunchType.CheckOut, WeComPunchMark.None)
            .WeComPunch("17:30", PunchType.CheckOut, WeComPunchMark.None).Run()
            .Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();

    [Fact]
    public void Mismatch_suspends_penalties_and_keeps_the_raw_result()
    {
        var result = WhiteShiftWithNightPunches().Run();

        result.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.ShiftMismatch);
        result.Figures.LateMinutes.ShouldBe(0);
        result.Segments.ShouldAllBe(s => s.LateMinutes == 0 && s.Flags == AttendanceIssueFlags.None);
        result.RawFigures.ShouldNotBeNull();
        result.RawFigures!.LateMinutes.ShouldBe(7);
        result.RawFigures.IssueFlags.HasFlag(AttendanceIssueFlags.Late).ShouldBeTrue();
    }

    [Fact]
    public void Confirmed_schedule_skips_the_check()
    {
        var result = WhiteShiftWithNightPunches().ScheduleConfirmed().Run();

        result.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.ShiftMismatch).ShouldBeFalse();
        result.Figures.LateMinutes.ShouldBe(7);
        result.RawFigures.ShouldBeNull();
    }

    [Fact]
    public void Hire_day_exemption_covers_shift_mismatch()
        => WhiteShiftWithNightPunches().HireDay().Run().Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);

    [Fact]
    public void Excusal_after_suspension_keeps_the_original_raw_result()
    {
        var result = WhiteShiftWithNightPunches().Excuse(AttendanceIssueFlags.ShiftMismatch).Run();

        result.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        result.Figures.LateMinutes.ShouldBe(0);
        result.RawFigures!.LateMinutes.ShouldBe(7);
    }
}
