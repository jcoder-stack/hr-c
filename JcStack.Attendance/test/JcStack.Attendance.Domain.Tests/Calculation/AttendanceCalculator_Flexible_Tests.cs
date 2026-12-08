using System;
using System.Linq;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public class AttendanceCalculator_Flexible_Tests
{
    private static SegmentOutcome Seg(DayResult r, int i = 0) => r.Segments[i];

    [Theory]
    [InlineData(0, "08:40", "18:10", 0, 0, 0, "08:40", "18:10")]   // 弹性窗口内到岗，应下班跟着到岗
    [InlineData(0, "09:20", "18:30", 20, 0, 0, "09:00", "18:30")]  // 晚于窗口末端：期望上班钳到窗口末端
    [InlineData(0, "09:20", "18:20", 20, 10, 0, "09:00", "18:30")]
    [InlineData(0, "07:30", "17:00", 0, 30, 0, "08:00", "17:30")]  // 早到不能早走
    [InlineData(0, "09:45", "18:30", 0, 0, 60, "09:00", "18:30")]  // 超过宽限折成旷工，应下班不变
    [InlineData(0, "08:00", "16:00", 0, 0, 120, "08:00", "17:30")]
    [InlineData(15, "09:10", "18:30", 0, 0, 0, "09:00", "18:30")]  // 容忍在钳位之后起算
    [InlineData(15, "09:16", "18:30", 16, 0, 0, "09:00", "18:30")]
    public void D1_Expected_Times_Follow_The_Arrival_Within_The_Flex_Window(int tolerance, string checkIn, string checkOut, int late, int early, int absent, string expectedStart, string expectedEnd)
    {
        var r = For(FL(tolerance)).Punches(checkIn, checkOut).Run();
        (r.Figures.LateMinutes, r.Figures.EarlyLeaveMinutes, r.Figures.AbsentMinutes).ShouldBe((late, early, absent));
        Seg(r).ExpectedStartUtc.ShouldBe(Utc(expectedStart)); Seg(r).ExpectedEndUtc.ShouldBe(Utc(expectedEnd));
    }

    [Fact] public void D5_Exact_Window_Start() { var r = For(FL()).Punches("08:00", "17:30").Run(); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); }
    [Fact] public void D6_Single_Morning_Punch_Is_CheckIn()
    { var r = For(FL()).Punches("08:30").Run(); Seg(r).CheckInUtc.ShouldBe(Utc("08:30")); Seg(r).Flags.ShouldBe(AttendanceIssueFlags.MissingCheckOut); r.Figures.AbsentMinutes.ShouldBe(0); }
    [Fact] public void D7_Single_Afternoon_Punch_Is_CheckOut()
    { var r = For(FL()).Punches("18:00").Run(); Seg(r).CheckOutUtc.ShouldBe(Utc("18:00")); Seg(r).Flags.ShouldBe(AttendanceIssueFlags.MissingCheckIn); r.Figures.AbsentMinutes.ShouldBe(0); }
    [Fact] public void D8_No_Punches() { var r = For(FL()).Run(); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Absent); r.Figures.AbsentMinutes.ShouldBe(570); }
    [Fact] public void D9_A_Leave_At_The_Start_Shifts_The_Expected_Start_And_Reduces_The_Required_Work()
    {
        var r = For(FL()).Leave("08:00", "10:00").Punches("10:05", "18:05").Run();
        Seg(r).ExpectedStartUtc.ShouldBe(Utc("10:00")); r.Figures.LateMinutes.ShouldBe(5); Seg(r).ExpectedEndUtc.ShouldBe(Utc("17:30")); r.Figures.EarlyLeaveMinutes.ShouldBe(0); r.Figures.AbsentMinutes.ShouldBe(0);

        var beyondGrace = For(FL()).Leave("08:00", "10:00").Punches("10:45", "18:00").Run();
        Seg(beyondGrace).ExpectedStartUtc.ShouldBe(Utc("10:00")); beyondGrace.Figures.AbsentMinutes.ShouldBe(60); beyondGrace.Figures.LateMinutes.ShouldBe(0);

        var morningHalfDay = For(FL()).LeaveHalfDay(DayPart.Morning).Punches("12:05", "18:00").Run();
        Seg(morningHalfDay).ExpectedStartUtc.ShouldBe(Utc("12:00")); morningHalfDay.Figures.LateMinutes.ShouldBe(5);
        Seg(morningHalfDay).ExpectedEndUtc.ShouldBe(Utc("17:30")); morningHalfDay.Figures.EarlyLeaveMinutes.ShouldBe(0);
    }

    [Fact] public void D10_Afternoon_Half_Day_Leave()
    {
        // 08:00 到岗，当天应下班 17:30：下午半天是 12:00–17:30，不是一直算到最晚下班 18:30
        var r = For(FL()).LeaveHalfDay(DayPart.Afternoon).Punches("08:00", "12:05").Run();
        Seg(r).ExpectedEndUtc.ShouldBe(Utc("12:00")); r.Figures.EarlyLeaveMinutes.ShouldBe(0); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); r.AppliedRequests.Single().RawMinutes.ShouldBe(330); r.Figures.LeaveMinutes.ShouldBe(330);
    }
    [Fact] public void D11_Four_Punch_Flexible_Shift()
    {
        var r = For(FL4()).Punches("08:30", "12:00", "13:00", "18:00").Run();
        r.Segments.Count.ShouldBe(2); Seg(r, 0).ExpectedStartUtc.ShouldBe(Utc("08:30")); Seg(r, 0).ExpectedEndUtc.ShouldBe(Utc("12:00")); Seg(r, 1).ExpectedStartUtc.ShouldBe(Utc("13:00")); Seg(r, 1).ExpectedEndUtc.ShouldBe(Utc("18:00"));
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); r.Figures.TotalWorkMinutes.ShouldBe(510);

        var twoPunches = For(FL4()).Punches("08:30", "18:00").Run();
        Seg(twoPunches, 0).Flags.ShouldBe(AttendanceIssueFlags.MissingCheckOut); Seg(twoPunches, 1).Flags.ShouldBe(AttendanceIssueFlags.MissingCheckIn); twoPunches.Figures.AbsentMinutes.ShouldBe(0);
    }

    [Fact] public void D12_Whole_Day_Trip_Without_Punches()
    { var r = For(FL()).TripWholeDay().Run(); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); r.Figures.TotalWorkMinutes.ShouldBe(570); r.Figures.BusinessTripMinutes.ShouldBe(570); }
    [Fact] public void D17_Outing_Until_Expected_End_Prevents_Early_Leave()
    {
        var r = For(FL()).Outing("13:00", "17:30").Punches("08:00", "13:00").Run();
        Seg(r).ExpectedEndUtc.ShouldBe(Utc("17:30")); r.Figures.EarlyLeaveMinutes.ShouldBe(0); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); r.Figures.TotalWorkMinutes.ShouldBe(570);
    }
    [Fact] public void D18_Middle_Punch_Is_Unused()
    { var r = For(FL()).Punches("08:30", "12:30", "18:00").Run(); Seg(r).CheckInUtc.ShouldBe(Utc("08:30")); Seg(r).CheckOutUtc.ShouldBe(Utc("18:00")); r.Warnings.ShouldContain(w => w.Code == WarningCodes.UnusedPunches); }
    [Fact] public void D25_Rest_Period_Is_Not_A_Time_To_Arrive()
    {
        // 上午请假到休息开始，下午 13:31 到岗：期望上班顺延到休息结束，只记 1 分钟迟到
        var r = For(FLR()).Leave("09:00", "12:00").Punches("13:31", "20:08").Run();
        Seg(r).ExpectedStartUtc.ShouldBe(Utc("13:30"));
        r.Figures.LateMinutes.ShouldBe(1); r.Figures.AbsentMinutes.ShouldBe(0);
    }

    [Fact] public void D26_Rest_Period_Leaves_A_Normal_Day_Untouched()
    {
        var r = For(FLR()).Punches("08:00", "17:30").Run();
        Seg(r).ExpectedEndUtc.ShouldBe(Utc("17:30"));
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); r.Figures.TotalWorkMinutes.ShouldBe(480);
    }

    [Fact] public void D27_Leaving_Before_An_Afternoon_Leave_Only_Crosses_The_Rest_Period()
    {
        // 请假从 13:30 起覆盖到名义结束，期望下班不早于请假开始；12:03 走与 13:30 之间隔着休息，扣掉后早退为零
        var r = For(FLR()).Leave("13:30", "18:30").Punches("08:55", "12:03").Run();
        Seg(r).ExpectedEndUtc.ShouldBe(Utc("13:30"));
        r.Figures.EarlyLeaveMinutes.ShouldBe(0); r.Figures.AbsentMinutes.ShouldBe(0);
    }


    [Fact] public void D28_Leave_Resuming_At_The_End_Of_The_Rest_Period_Still_Pushes_The_Expected_Start()
    {
        // 上午请假到休息开头、下午又从休息结束起请一段：期望上班要一路推到第二段假结束，不能停在休息结束
        var r = For(FLR()).Leave("09:00", "12:00").Leave("13:30", "14:30").Punches("14:35", "18:30").Run();
        Seg(r).ExpectedStartUtc.ShouldBe(Utc("14:30"));
        r.Figures.LateMinutes.ShouldBe(5); r.Figures.AbsentMinutes.ShouldBe(0);
    }

    [Fact] public void D29_A_Request_Starting_Inside_The_Flex_Window_Counts_As_Arrival_Without_A_Punch()
    {
        // 当天整天外出、没有打卡：外出从 08:30 起，视同 08:30 到岗，08:00–08:30 不算旷工
        var outing = For(FLR()).Outing("08:30", "18:30").Run();
        outing.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); outing.Figures.AbsentMinutes.ShouldBe(0); outing.Figures.OutingMinutes.ShouldBe(480);

        var leave = For(FLR()).Leave("09:00", "1.18:30").Run();
        leave.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); leave.Figures.AbsentMinutes.ShouldBe(0); leave.Figures.LeaveMinutes.ShouldBe(480);

        // 10:00 已在弹性窗口外，不能视同到岗：08:00–10:00 照判旷工
        For(FLR()).Leave("10:00", "18:30").Run().Figures.AbsentMinutes.ShouldBe(120);
    }

    [Theory]
    [InlineData("08:00", 240)]
    [InlineData("08:30", 270)]
    [InlineData("09:00", 300)]
    public void D32_Afternoon_Half_Day_Runs_From_The_Rest_End_To_The_Arrival_Based_Expected_End(string arrival, int leaveMinutes)
    {
        // 弹性班半天按当天实际时段切：应下班 = 到岗 + 净工时 + 休息，下午半天是 13:30 到应下班
        var r = For(FLR()).LeaveHalfDay(DayPart.Afternoon).Punches(arrival, "12:00").Run();
        r.Figures.LeaveMinutes.ShouldBe(leaveMinutes); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }

    [Fact] public void D33_Half_Day_Leaves_And_Trips_On_A_Rest_Period_Shift_Are_Half_A_Day()
    {
        var leave = For(FLR()).LeaveHalfDay(DayPart.Morning).Punches("13:30", "17:30").Run();
        leave.Figures.LeaveMinutes.ShouldBe(240); leave.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);

        var trip = For(FLR()).Trip(DayPart.Afternoon).Punches("08:00", "12:00").Run();
        trip.Figures.BusinessTripMinutes.ShouldBe(240); trip.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }

    [Fact] public void D35_Leave_In_The_Middle_Of_The_Day_Does_Not_Shorten_The_Required_Stay()
    {
        // 08:00 到岗、09:00–11:30 请假：还要上 5.5 小时班，应下班 17:30；15:00 走差 2.5 小时
        var r = For(FLR()).Ladder(null, null, null, null).Leave("09:00", "11:30").Punches("08:00", "15:00").Run();
        Seg(r).ExpectedEndUtc.ShouldBe(Utc("17:30"));
        r.Figures.EarlyLeaveMinutes.ShouldBe(150);

        For(FLR()).Leave("09:00", "11:30").Punches("08:00", "17:30").Run().Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }

}
