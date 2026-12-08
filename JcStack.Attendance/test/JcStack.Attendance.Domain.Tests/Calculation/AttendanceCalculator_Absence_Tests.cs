using System;
using System.Linq;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public class AttendanceCalculator_Absence_Tests
{
    private static SegmentOutcome Seg(DayResult r, int i) => r.Segments[i];

    private static Policy.Shift ShiftOf(string code) => code switch { "FX2" => FX2(), "FX4" => FX4(), _ => NIGHT() };

    [Theory]
    [InlineData("FX2", "", 570, AttendanceIssueFlags.Absent)]                       // 整天无卡、无覆盖
    [InlineData("NIGHT", "", 600, AttendanceIssueFlags.Absent)]
    [InlineData("FX4", "13:20,17:30", 230, AttendanceIssueFlags.Absent)]           // 一段无卡即整段旷工
    [InlineData("FX4", "13:00", 230, AttendanceIssueFlags.Absent | AttendanceIssueFlags.MissingCheckOut)] // 上午段之后才到，是下午进卡
    [InlineData("FX2", "08:00", 0, AttendanceIssueFlags.MissingCheckOut)]          // 单段只缺一张卡只是缺卡，不记旷工
    [InlineData("FX2", "17:30", 0, AttendanceIssueFlags.MissingCheckIn)]
    [InlineData("FX2", "08:00,08:05", 0, AttendanceIssueFlags.MissingCheckOut)]    // 单段班没有另一段可借：两张进卡不当成下班卡
    public void C1_Segments_Without_Punches_Are_Absent_And_A_Single_Missing_Punch_Is_Only_Missing(string shift, string punches, int absent, AttendanceIssueFlags flags)
    {
        var r = For(ShiftOf(shift)).Punches(punches.Split(',', StringSplitOptions.RemoveEmptyEntries)).Run();
        r.Figures.AbsentMinutes.ShouldBe(absent); r.Figures.IssueFlags.ShouldBe(flags);
    }

    [Theory]
    [InlineData("FX4", "default", "08:45,11:50,13:20,17:30", 0, 0, 60, AttendanceIssueFlags.Absent)]     // 超过宽限折一档
    [InlineData("FX4", "default", "08:30,11:50,13:20,17:30", 30, 0, 0, AttendanceIssueFlags.Late)]      // 等于宽限仍是迟到
    [InlineData("FX4", "default", "08:31,11:50,13:20,17:30", 0, 0, 60, AttendanceIssueFlags.Absent)]
    [InlineData("FX4", "default", "09:15,11:50,13:20,17:30", 0, 0, 120, AttendanceIssueFlags.Absent)]   // 按步长向上取整
    [InlineData("FX4", "default", "10:05,11:50,13:20,17:30", 0, 0, 180, AttendanceIssueFlags.Absent)]
    [InlineData("FX4", "default", "08:00,11:50,13:20,16:00", 0, 0, 120, AttendanceIssueFlags.Absent)]   // 早退一侧同样折算
    [InlineData("FX4", "default", "08:00,11:50,14:10,17:30", 0, 0, 60, AttendanceIssueFlags.Absent)]    // 下午迟到折在下午段
    [InlineData("FX4", "default", "08:00,11:00,13:20,17:30", 0, 0, 60, AttendanceIssueFlags.Absent)]    // 上午早退折在上午段
    [InlineData("FX4", "default", "09:15,11:50", 0, 0, 370, AttendanceIssueFlags.Absent)]               // 折算与整段旷工相加
    [InlineData("FX2", "default", "08:45,16:30", 0, 0, 120, AttendanceIssueFlags.Absent)]               // 两侧各自折算再相加
    [InlineData("FX2", "default", "08:45,17:20", 0, 10, 60, AttendanceIssueFlags.Absent | AttendanceIssueFlags.EarlyLeave)]
    [InlineData("FX4", "late-off", "09:15,11:50,13:20,17:30", 75, 0, 0, AttendanceIssueFlags.Late)]     // 迟到一侧没配宽限就不折算
    [InlineData("FX4", "15/30", "08:40,11:50,13:20,17:30", 0, 0, 60, AttendanceIssueFlags.Absent)]
    [InlineData("FX4", "15/30", "08:15,11:50,13:20,17:30", 15, 0, 0, AttendanceIssueFlags.Late)]
    public void C7_The_Absence_Ladder_Converts_Lateness_And_Early_Leave_Beyond_The_Grace(string shift, string ladder, string punches,
        int late, int early, int absent, AttendanceIssueFlags flags)
    {
        var scenario = For(ShiftOf(shift));
        if (ladder == "late-off") scenario.Ladder(null, null, 30, 60);
        else if (ladder == "15/30") scenario.Ladder(15, 30, 15, 30);
        var r = scenario.Punches(punches.Split(',')).Run();
        (r.Figures.LateMinutes, r.Figures.EarlyLeaveMinutes, r.Figures.AbsentMinutes).ShouldBe((late, early, absent));
        r.Figures.IssueFlags.ShouldBe(flags);
    }

    [Fact] public void C18_Ladder_Is_Capped_By_Segment_Minutes_On_Both_Sides()
    {
        Seg(For(FX4()).Punches("11:40", "11:50", "13:20", "17:30").Run(), 0).AbsentMinutes.ShouldBe(230);
        Seg(For(FX4()).Punches("08:00", "11:50", "13:20", "13:21").Run(), 1).AbsentMinutes.ShouldBe(250);
    }
    [Fact] public void C17_Issues_Disabled_Keeps_Segment_Flags_And_Ladder_Minutes_Only()
    {
        var r = For(FX2()).WithoutIssues().Run(); Seg(r, 0).Flags.ShouldBe(AttendanceIssueFlags.Absent); Seg(r, 0).AbsentMinutes.ShouldBe(570); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); r.Figures.AbsentMinutes.ShouldBe(0);
        var fx4 = For(FX4()).WithoutIssues().Run(); Seg(fx4, 1).AbsentMinutes.ShouldBe(250); fx4.Figures.AbsentMinutes.ShouldBe(0); fx4.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        var ladder = For(FX4()).WithoutIssues().Punches("08:45", "11:50", "13:20", "17:30").Run(); Seg(ladder, 0).AbsentMinutes.ShouldBe(60); ladder.Figures.AbsentMinutes.ShouldBe(0); ladder.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }

    [Fact] public void A12_Outing_Punches_Only_Count_Toward_PunchCount()
    {
        var r = For(FX4()).Punch("08:00", PunchKind.Outing).Punch("11:50", PunchKind.Outing).Punches("13:20", "17:30").Run();
        r.Figures.PunchCount.ShouldBe(4); Seg(r, 0).CheckInUtc.ShouldBeNull(); Seg(r, 0).Flags.ShouldBe(AttendanceIssueFlags.Absent); Seg(r, 0).AbsentMinutes.ShouldBe(230); r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.UnusedPunches);
    }

    [Fact] public void C24_Without_A_Ladder_Lateness_Is_Recorded_As_It_Happened()
    {
        // 企微口径：不折算。迟到 69 分钟就记 69 分钟迟到，不扣旷工
        var r = For(FX2()).Ladder(null, null, null, null).Punches("09:09", "17:30").Run();
        r.Figures.LateMinutes.ShouldBe(69); r.Figures.AbsentMinutes.ShouldBe(0);
        r.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.Late);
    }
}
