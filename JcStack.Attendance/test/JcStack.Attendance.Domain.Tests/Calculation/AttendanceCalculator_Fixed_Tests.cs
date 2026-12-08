using System;
using System.Linq;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

// Shouldly 4.3.0 的 ShouldHaveFlag/ShouldNotHaveFlag 扩展方法以 System.Enum 为接收类型，
// 具体枚举值无法通过装箱转换匹配到扩展方法，故在此提供等价的强类型断言
internal static class AttendanceIssueFlagsAssertions
{
    public static void ShouldHaveFlag(this AttendanceIssueFlags actual, AttendanceIssueFlags expected) => (actual & expected).ShouldBe(expected);
    public static void ShouldNotHaveFlag(this AttendanceIssueFlags actual, AttendanceIssueFlags expected) => (actual & expected).ShouldBe(AttendanceIssueFlags.None);
}

public class AttendanceCalculator_Fixed_Tests
{
    private static SegmentOutcome Seg(DayResult r, int i) => r.Segments[i];

    // ---- A. 归段与进出卡 ----
    [Theory]
    [InlineData("FX4", "07:58", "11:51", "13:19", "17:31")]
    [InlineData("FX4", "08:00", "12:30", "13:20", "17:30")]       // 两段之间中点前的卡是上午出卡
    [InlineData("FX4", "08:00", "11:50", "12:40", "17:30")]       // 中点后的卡是下午进卡
    [InlineData("FX4", "07:58", "12:40", "13:15", "17:31")]       // 上午段拖到中点后才打下班卡、紧接着打下午上班卡，不能报缺出卡
    [InlineData("NIGHT", "19:58", "1.02:03", "1.03:59", "1.08:02")]
    [InlineData("NIGHT", "19:33", "1.02:07", "1.02:40", "1.08:10")] // 02:07 下班、02:40 就回来打第二段上班卡，不能都落在第一段
    public void A1_Four_Punches_Each_Land_On_Their_Own_Side_Of_Two_Segments(string shift, string in0, string out0, string in1, string out1)
    {
        var r = For(shift == "NIGHT" ? NIGHT() : FX4()).Punches(in0, out0, in1, out1).Run();
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        (Seg(r, 0).CheckInUtc, Seg(r, 0).CheckOutUtc, Seg(r, 1).CheckInUtc, Seg(r, 1).CheckOutUtc).ShouldBe((Utc(in0), Utc(out0), Utc(in1), Utc(out1)));
        r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.UnusedPunches);
    }
    [Fact] public void A4_Two_Punches_On_One_Side_Keep_The_Outer_One_And_Leave_The_Other_Side_Missing()
    {
        var morning = For(FX4()).Punches("08:00", "08:05", "13:20", "17:30").Run();
        Seg(morning, 0).CheckInUtc.ShouldBe(Utc("08:00")); Seg(morning, 0).CheckOutUtc.ShouldBeNull(); Seg(morning, 0).Flags.ShouldBe(AttendanceIssueFlags.MissingCheckOut);
        morning.Warnings.ShouldContain(w => w.Code == WarningCodes.UnusedPunches && w.Message.Contains("1")); morning.Figures.PunchCount.ShouldBe(4);

        var afternoon = For(FX4()).Punches("08:00", "11:50", "17:20", "17:31").Run();
        Seg(afternoon, 1).CheckOutUtc.ShouldBe(Utc("17:31")); Seg(afternoon, 1).CheckInUtc.ShouldBeNull(); Seg(afternoon, 1).Flags.ShouldBe(AttendanceIssueFlags.MissingCheckIn);
    }
    [Fact] public void A6_A_Single_Punch_Late_In_The_Day_Is_The_Checkout_Of_Its_Segment_And_The_Other_Segment_Is_Absent()
    {
        var r = For(FX4()).Punches("11:55").Run();
        Seg(r, 0).CheckOutUtc.ShouldBe(Utc("11:55")); Seg(r, 0).Flags.ShouldBe(AttendanceIssueFlags.MissingCheckIn);
        Seg(r, 1).Flags.ShouldBe(AttendanceIssueFlags.Absent);
        r.Figures.AbsentMinutes.ShouldBe(250); Seg(r, 0).AbsentMinutes.ShouldBe(0);

        var night = For(NIGHT()).Punches("1.08:02").Run();
        Seg(night, 1).CheckOutUtc.ShouldBe(Utc("1.08:02")); Seg(night, 1).Flags.ShouldBe(AttendanceIssueFlags.MissingCheckIn); Seg(night, 0).Flags.ShouldBe(AttendanceIssueFlags.Absent);
    }
    [Fact] public void A7_Three_Segment_Shift_Splits_Punches_At_Midpoints_Between_Segments()
    {
        var r = For(FX3()).Punches("08:00", "12:00", "13:00", "14:45", "15:15", "17:30").Run();
        Seg(r, 1).CheckOutUtc.ShouldBe(Utc("14:45")); Seg(r, 2).CheckInUtc.ShouldBe(Utc("15:15")); Seg(r, 1).EarlyLeaveMinutes.ShouldBe(15); Seg(r, 2).LateMinutes.ShouldBe(0); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.EarlyLeave);
    }

    [Fact] public void A13_Fifth_Punch_Inside_Afternoon_Segment_Is_Unused_Without_Flags()
    {
        var r = For(FX4()).Punches("07:58", "11:51", "13:19", "15:00", "17:31").Run();
        r.Warnings.ShouldContain(w => w.Code == WarningCodes.UnusedPunches); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }

    [Fact] public void A16_Late_Morning_Pair_Stays_In_The_Morning_When_The_Afternoon_Has_No_Punch()
    {
        // emp18 8/29：只打 10:12、12:13，两张都晚于上午段中点，按首段退化取一进一出；下午段无卡是整段旷工，
        // 不能把已作进卡的 10:12 再当上午出卡、把 12:13 让给下午作进卡。企微记下班 1 为 12:13、下午旷工 250
        var r = For(FX4()).Ladder(60, 1, null, null).Punches("10:12", "12:13").Run();
        Seg(r, 0).CheckInUtc.ShouldBe(Utc("10:12")); Seg(r, 0).CheckOutUtc.ShouldBe(Utc("12:13"));
        Seg(r, 0).EarlyLeaveMinutes.ShouldBe(0); Seg(r, 0).AbsentMinutes.ShouldBe(132);
        Seg(r, 1).CheckInUtc.ShouldBeNull(); Seg(r, 1).Flags.ShouldBe(AttendanceIssueFlags.Absent); Seg(r, 1).AbsentMinutes.ShouldBe(250);
        r.Figures.AbsentMinutes.ShouldBe(382); r.Figures.EarlyLeaveMinutes.ShouldBe(0); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Absent);
    }

    [Fact] public void A17_Early_Afternoon_Pair_Stays_In_The_Afternoon_When_The_Morning_Has_No_Punch()
    {
        // 只打 12:40、14:00，两张都早于下午段中点，按末段退化取一进一出；上午段无卡是整段旷工，不能把 12:40 让给上午作出卡
        var r = For(FX4()).Ladder(null, null, null, null).Punches("12:40", "14:00").Run();
        Seg(r, 0).CheckOutUtc.ShouldBeNull(); Seg(r, 0).Flags.ShouldBe(AttendanceIssueFlags.Absent); Seg(r, 0).AbsentMinutes.ShouldBe(230);
        Seg(r, 1).CheckInUtc.ShouldBe(Utc("12:40")); Seg(r, 1).CheckOutUtc.ShouldBe(Utc("14:00")); Seg(r, 1).EarlyLeaveMinutes.ShouldBe(210);
    }

    // ---- B. 迟到 / 早退 / 容忍 ----
    [Theory]
    [InlineData(0, 0, false, "08:00", "17:30", 0, 0, AttendanceIssueFlags.None)]        // 正点上下班
    [InlineData(0, 0, false, "08:00:31", "17:30", 0, 0, AttendanceIssueFlags.None)]     // 秒截到分钟，不四舍五入
    [InlineData(0, 0, false, "08:00", "17:29:59", 0, 1, AttendanceIssueFlags.EarlyLeave)]
    [InlineData(0, 0, false, "08:27", "17:30", 27, 0, AttendanceIssueFlags.Late)]
    [InlineData(0, 0, false, "08:00", "17:29", 0, 1, AttendanceIssueFlags.EarlyLeave)]  // 早退没有默认容忍
    [InlineData(10, 0, false, "08:10", "17:30", 0, 0, AttendanceIssueFlags.None)]       // 容忍边界
    [InlineData(10, 0, false, "08:11", "17:30", 11, 0, AttendanceIssueFlags.Late)]      // 超出容忍按全部迟到分钟记
    [InlineData(30, 0, false, "08:27", "17:30", 0, 0, AttendanceIssueFlags.None)]
    [InlineData(30, 0, true, "08:31", "17:30", 31, 0, AttendanceIssueFlags.Late)]       // 超出容忍、未到折算宽限
    [InlineData(0, 5, false, "08:00", "17:27", 0, 0, AttendanceIssueFlags.None)]        // 早退容忍内不记
    public void B1_Late_And_Early_Leave_Follow_The_Shift_Tolerances(int lateTolerance, int earlyTolerance, bool wideLadder, string checkIn, string checkOut,
        int late, int early, AttendanceIssueFlags flags)
    {
        var scenario = For(FX4(lateTolerance)).EarlyTolerance(earlyTolerance);
        if (wideLadder) scenario.Ladder(60, 60, 30, 60);
        var r = scenario.Punches(checkIn, "11:50", "13:20", checkOut).Run();
        r.Figures.LateMinutes.ShouldBe(late); r.Figures.EarlyLeaveMinutes.ShouldBe(early); r.Figures.IssueFlags.ShouldBe(flags); r.Figures.AbsentMinutes.ShouldBe(0);
    }
    [Fact] public void B4_Early_Leave_Equal_To_Grace_Is_Not_Converted()
    {
        var r = For(FX4()).Punches("08:00", "11:50", "13:20", "17:00").Run();
        Seg(r, 1).Flags.ShouldBe(AttendanceIssueFlags.EarlyLeave); r.Figures.EarlyLeaveMinutes.ShouldBe(30);
        Seg(r, 1).EarlyLeaveMinutes.ShouldBe(30); Seg(r, 1).AbsentMinutes.ShouldBe(0);
    }
    [Fact] public void B5_Segments_Are_Independent() { var r = For(FX4()).Punches("08:00", "11:40", "13:25", "17:30").Run(); Seg(r, 0).EarlyLeaveMinutes.ShouldBe(10); Seg(r, 1).LateMinutes.ShouldBe(5); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Late | AttendanceIssueFlags.EarlyLeave); }
    [Fact] public void B8_Tolerance_Equal_To_Grace_Skips_Late_Band()
    {
        For(FX4(30)).Ladder(30, 60, 30, 60).Punches("08:30", "11:50", "13:20", "17:30").Run().Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        var r = For(FX4(30)).Ladder(30, 60, 30, 60).Punches("08:31", "11:50", "13:20", "17:30").Run();
        Seg(r, 0).LateMinutes.ShouldBe(0); Seg(r, 0).AbsentMinutes.ShouldBe(60); Seg(r, 0).Flags.ShouldNotHaveFlag(AttendanceIssueFlags.Late);
    }
    [Fact] public void B9_Late_And_Early_Leave_Coexist_In_One_Segment()
    { var r = For(FX4()).Punches("08:00", "11:50", "13:25", "17:00").Run(); Seg(r, 1).LateMinutes.ShouldBe(5); Seg(r, 1).EarlyLeaveMinutes.ShouldBe(30); Seg(r, 1).AbsentMinutes.ShouldBe(0); }
    // ---- E. 覆盖（固定班） ----
    [Fact] public void E1_Whole_Day_Leave_Without_Punches()
    {
        var r = For(FX4()).LeaveHalfDay(Day, DayPart.Morning, Day, DayPart.Afternoon).Run();
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); r.Figures.TotalWorkMinutes.ShouldBe(0); r.AppliedRequests.Single().RawMinutes.ShouldBe(480); r.Figures.LeaveMinutes.ShouldBe(480);
    }
    [Fact] public void E2_Morning_Half_Day_Leave_Rounds_Up()
    {
        var r = For(FX4()).LeaveHalfDay(DayPart.Morning).Punches("13:20", "17:30").Run();
        Seg(r, 0).Flags.ShouldBe(AttendanceIssueFlags.None); Seg(r, 0).WorkMinutes.ShouldBe(0); Seg(r, 1).WorkMinutes.ShouldBe(250);
        r.AppliedRequests.Single().RawMinutes.ShouldBe(230); r.Figures.LeaveMinutes.ShouldBe(240);
        Seg(r, 0).AbsentMinutes.ShouldBe(0); r.Figures.AbsentMinutes.ShouldBe(0);
    }
    [Fact] public void E3_Afternoon_Half_Day_Leave_On_Single_Segment_Shift()
    {
        var r = For(FX2()).LeaveHalfDay(DayPart.Afternoon).Punches("08:00", "12:05").Run();
        Seg(r, 0).ExpectedEndUtc.ShouldBe(Utc("12:00")); r.Figures.EarlyLeaveMinutes.ShouldBe(0); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); r.AppliedRequests.Single().RawMinutes.ShouldBe(330); r.Figures.LeaveMinutes.ShouldBe(330);
    }
    [Fact] public void E4_Hourly_Leaves_At_Segment_Edges_Shift_The_Expected_Start_And_End()
    {
        var start = For(FX4()).Leave("08:00", "10:00").Punches("10:05", "11:50", "13:20", "17:30").Run();
        Seg(start, 0).ExpectedStartUtc.ShouldBe(Utc("10:00")); Seg(start, 0).LateMinutes.ShouldBe(5); start.AppliedRequests.Single().RawMinutes.ShouldBe(120); start.Figures.LeaveMinutes.ShouldBe(120);

        var end = For(FX4()).Leave("16:00", "17:30").Punches("08:00", "11:50", "13:20", "15:58").Run();
        Seg(end, 1).ExpectedEndUtc.ShouldBe(Utc("16:00")); Seg(end, 1).EarlyLeaveMinutes.ShouldBe(2);

        var acrossLunch = For(FX4()).Leave("11:00", "14:00").Punches("08:00", "11:00", "14:00", "17:30").Run();
        Seg(acrossLunch, 0).ExpectedEndUtc.ShouldBe(Utc("11:00")); Seg(acrossLunch, 1).ExpectedStartUtc.ShouldBe(Utc("14:00"));
        acrossLunch.AppliedRequests.Single().RawMinutes.ShouldBe(90); acrossLunch.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);

        var both = For(FX4()).Leave("08:00", "09:00").Leave("16:30", "17:30").Punches("09:00", "11:50", "13:20", "16:30").Run();
        both.AppliedRequests.Count.ShouldBe(2); Seg(both, 0).ExpectedStartUtc.ShouldBe(Utc("09:00")); Seg(both, 1).ExpectedEndUtc.ShouldBe(Utc("16:30")); both.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }
    [Fact] public void E6_Hourly_Leave_In_Middle_Keeps_Expectations_And_Reduces_Work()
    {
        var r = For(FX4()).Leave("10:00", "11:00").Punches("08:00", "11:50", "13:20", "17:30").Run();
        Seg(r, 0).ExpectedStartUtc.ShouldBe(Utc("08:00")); Seg(r, 0).ExpectedEndUtc.ShouldBe(Utc("11:50")); Seg(r, 0).WorkMinutes.ShouldBe(170); r.AppliedRequests.Single().RawMinutes.ShouldBe(60);
    }
    [Fact] public void E7_Leave_Counts_Only_Its_Intersection_With_The_Shift_And_A_Leave_Entirely_Outside_Is_Warned()
    {
        var beyond = For(FX4()).Leave("08:00", "20:00").Run();
        beyond.AppliedRequests.Single().RawMinutes.ShouldBe(480); beyond.Warnings.ShouldNotContain(w => w.Code == WarningCodes.RequestOutsideShift);

        var outside = For(FX4()).Leave("19:00", "21:00").Punches("08:00", "11:50", "13:20", "17:30").Run();
        outside.AppliedRequests.Single().RawMinutes.ShouldBe(0); outside.AppliedRequests.Single().EffectiveMinutes.ShouldBe(0);
        outside.Warnings.ShouldContain(w => w.Code == WarningCodes.RequestOutsideShift);
    }
    [Fact] public void E11_Outing_Covering_Whole_Afternoon_Without_Punches()
    {
        var r = For(FX4()).Outing("13:20", "17:30").Punches("08:00", "11:50").Run();
        Seg(r, 1).Flags.ShouldBe(AttendanceIssueFlags.None); Seg(r, 1).WorkMinutes.ShouldBe(250); r.AppliedRequests.Single().RawMinutes.ShouldBe(250); r.Figures.OutingMinutes.ShouldBe(270); r.Figures.TotalWorkMinutes.ShouldBe(480);
    }
    [Fact] public void E12_Outings_And_Trips_Inside_Present_Time_Do_Not_Double_Count()
    {
        var outing = For(FX4()).Outing("14:00", "16:00").Punches("08:00", "11:50", "13:20", "17:30").Run();
        outing.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); outing.Figures.TotalWorkMinutes.ShouldBe(480);

        var trip = For(FX2()).TripWholeDay().Punches("08:00", "17:30").Run();
        trip.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); trip.Figures.TotalWorkMinutes.ShouldBe(570); trip.Figures.BusinessTripMinutes.ShouldBe(570);
    }
    [Fact] public void E14_Overlapping_Leave_And_Outing_Count_Once_As_Leave()
    {
        var r = For(FX4()).Leave("10:00", "11:00").Outing("10:00", "11:00").Punches("08:00", "11:50", "13:20", "17:30").Run();
        r.Figures.TotalWorkMinutes.ShouldBe(420); r.Figures.LeaveMinutes.ShouldBe(60); r.Figures.OutingMinutes.ShouldBe(0);
        r.AppliedRequests.Single(a => a.Kind == AppliedRequestKind.Outing).RawMinutes.ShouldBe(0);
    }
    // 出差、外出期间请了假：请假的时段记请假、不算工时，出差、外出只记其余时段
    [Theory]
    [InlineData("trip", "10:00", "11:00", 60, 510, 510)]
    [InlineData("trip", "08:00", "17:30", 570, 0, 0)]
    [InlineData("outing", "10:00", "11:00", 60, 120, 510)]
    public void Leave_Within_A_Trip_Or_Outing_Counts_As_Leave(string kind, string from, string to, int leave, int request, int work)
    {
        var s = For(FX2()).Leave(from, to);
        var r = (kind == "trip" ? s.TripWholeDay() : s.Outing("09:00", "12:00").Punches("08:00", "17:30")).Run();
        r.Figures.LeaveMinutes.ShouldBe(leave);
        (kind == "trip" ? r.Figures.BusinessTripMinutes : r.Figures.OutingMinutes).ShouldBe(request);
        r.Figures.TotalWorkMinutes.ShouldBe(work);
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.RequestKindOverlap);
    }
    [Fact] public void E15_Makeup_Punch_Is_Used_As_CheckOut()
    { var r = For(FX4()).Punches("08:00", "11:50", "13:20").Punch("18:00", PunchKind.Normal, PunchSource.Makeup).Run(); Seg(r, 1).CheckOutUtc.ShouldBe(Utc("18:00")); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); }
    [Fact] public void E19_Hourly_Leave_Then_Arrival_Beyond_Grace_Converts_To_Absence()
    { var r = For(FX4()).Leave("08:00", "10:00").Punches("10:45", "11:50", "13:20", "17:30").Run(); Seg(r, 0).ExpectedStartUtc.ShouldBe(Utc("10:00")); Seg(r, 0).LateMinutes.ShouldBe(0); Seg(r, 0).AbsentMinutes.ShouldBe(60); }
    [Fact] public void E20_Morning_Trip_Plus_Afternoon_Punches()
    {
        var r = For(FX4()).Trip(DayPart.Morning).Punches("13:20", "17:30").Run();
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); r.Figures.TotalWorkMinutes.ShouldBe(480); r.AppliedRequests.Single().RawMinutes.ShouldBe(230); r.Figures.BusinessTripMinutes.ShouldBe(240);
    }
    [Fact] public void E22_Outing_At_Segment_Start_Shifts_Expected_Start_And_Counts_Work()
    {
        var r = For(FX4()).Outing("08:00", "09:00").Punches("09:02", "11:50", "13:20", "17:30").Run();
        Seg(r, 0).ExpectedStartUtc.ShouldBe(Utc("09:00")); Seg(r, 0).LateMinutes.ShouldBe(2); Seg(r, 0).WorkMinutes.ShouldBe(228); r.Figures.OutingMinutes.ShouldBe(60);
    }
    [Fact] public void E25_Three_Segment_Morning_Leave_Covers_Only_First_Segment()
    {
        var r = For(FX3()).LeaveHalfDay(DayPart.Morning).Punches("13:00", "15:00", "15:30", "17:30").Run();
        Seg(r, 0).Flags.ShouldBe(AttendanceIssueFlags.None); Seg(r, 0).WorkMinutes.ShouldBe(0); Seg(r, 1).Flags.ShouldBe(AttendanceIssueFlags.None); Seg(r, 2).Flags.ShouldBe(AttendanceIssueFlags.None); r.Figures.LeaveMinutes.ShouldBe(240);
    }
    [Fact] public void E27_Fully_Covered_Segment_With_Punches_Has_No_Work_And_No_Unused()
    {
        var r = For(FX4()).Leave("08:00", "11:50").Punches("08:00", "11:50", "13:20", "17:30").Run();
        Seg(r, 0).Flags.ShouldBe(AttendanceIssueFlags.None); Seg(r, 0).WorkMinutes.ShouldBe(0); r.Figures.PunchCount.ShouldBe(4); r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.UnusedPunches);
    }
    [Fact] public void E28_A_Segment_Fully_Covered_By_Requests_Has_A_Zero_Width_Expected_Span()
    {
        // 年假 08:00–17:00 接事假 17:00–17:30 盖满整天：应到应走是零宽，不能倒挂成 17:30–08:00
        var r = For(FX2()).Leave("08:00", "17:00", LeaveType.Annual).Leave("17:00", "17:30").Run();
        Seg(r, 0).ExpectedStartUtc.ShouldBe(Seg(r, 0).ExpectedEndUtc);
        Seg(r, 0).Flags.ShouldBe(AttendanceIssueFlags.None); r.Figures.AbsentMinutes.ShouldBe(0); r.Figures.LateMinutes.ShouldBe(0); r.Figures.EarlyLeaveMinutes.ShouldBe(0);

        var trip = For(FX4()).Trip(DayPart.Afternoon).Punches("07:58", "11:52").Run();
        Seg(trip, 1).ExpectedStartUtc.ShouldBe(Seg(trip, 1).ExpectedEndUtc);
        Seg(trip, 0).ExpectedStartUtc.ShouldBe(Utc("08:00")); Seg(trip, 0).ExpectedEndUtc.ShouldBe(Utc("11:50"));
        trip.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); trip.Figures.AbsentMinutes.ShouldBe(0); trip.Figures.TotalWorkMinutes.ShouldBe(480);
    }
    [Fact] public void F1_Expired_Makeup_Punch_Is_Dropped_And_Warned_And_The_Segment_Is_Treated_As_Missing()
    {
        var checkoutId = Guid.NewGuid();
        var r = For(FX2()).Punch("08:00").Punch("17:30", checkoutId).ExpiredMakeupPunches(checkoutId).Run();

        r.Warnings.ShouldContain(w => w.Code == WarningCodes.MakeupExpired && w.Message.Contains("1"));
        Seg(r, 0).Flags.ShouldHaveFlag(AttendanceIssueFlags.MissingCheckOut);
        // 剔除后的打卡数：核算只认剩下的那张签到卡，超期的补卡不算数
        r.Figures.PunchCount.ShouldBe(1);
    }
}
