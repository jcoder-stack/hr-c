using System.Linq;
using System;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>请假按起步时长计入的，判迟到、早退、旷工时也按起步时长算作请假时段：只往后补，到班次结束为止。</summary>
public class AttendanceCalculator_LeaveMinimum_Tests
{
    private static readonly LeaveRule OneHourMinimum = new(new DurationPolicy(60, 0, RoundingMode.Up, true), LeaveDurationBasis.ScheduledWorkdays);

    private static CalculationScenario Scenario(Shift shift) => For(shift).Ladder(null, null, null, null).Rule(LeaveType.Personal, OneHourMinimum);

    [Theory]
    [InlineData("08:30", 0)]
    [InlineData("08:45", 0)]
    [InlineData("09:00", 0)]
    [InlineData("09:10", 10)]
    public void Arrival_Within_The_Minimum_Is_Not_Late(string arrival, int late)
    {
        var r = Scenario(FX2()).Leave("08:00", "08:30").Punches(arrival, "17:30").Run();
        r.Figures.LateMinutes.ShouldBe(late);
        r.Figures.AbsentMinutes.ShouldBe(0);
        r.Figures.LeaveMinutes.ShouldBe(60);
        r.AppliedRequests.ShouldHaveSingleItem().RawMinutes.ShouldBe(30);
    }

    // 下班前的短假不往前补：提前走的照样记早退，请假时长仍按起步计
    [Fact] public void Leave_At_Shift_End_Is_Not_Padded_Backward()
    {
        var r = Scenario(FX2()).Leave("17:00", "17:30").Punches("08:00", "16:40").Run();
        r.Figures.EarlyLeaveMinutes.ShouldBe(20);
        r.Figures.LeaveMinutes.ShouldBe(60);
    }

    [Fact] public void Padding_Skips_The_Break_Between_Segments()
    {
        var r = Scenario(FX4()).Leave("11:20", "11:50").Punches("08:00", "11:20", "13:45", "17:30").Run();
        r.Figures.LateMinutes.ShouldBe(0);
        r.Figures.AbsentMinutes.ShouldBe(0);
        r.Figures.LeaveMinutes.ShouldBe(60);
    }

    [Fact] public void Flexible_Shift_Expects_Work_After_The_Padded_Leave()
    {
        var r = Scenario(FLR()).Leave("08:00", "08:30").Punches("08:50", "17:30").Run();
        r.Figures.LateMinutes.ShouldBe(0);
        r.Figures.EarlyLeaveMinutes.ShouldBe(0);
        r.Figures.AbsentMinutes.ShouldBe(0);
        r.Figures.LeaveMinutes.ShouldBe(60);
    }

    // 起步看申请本身：外出 70 分钟、起步 1 小时，其中 40 分钟按请假，外出只剩 30 分钟，不再抬回 1 小时
    [Fact] public void Minimum_Is_Judged_On_The_Request_Before_Overlap_Is_Taken_Out()
    {
        var r = Scenario(FX2()).OutingPolicy(new DurationPolicy(60, 0, RoundingMode.Up, true)).Outing("09:30", "10:40").Leave("10:00", "11:00").Punches("08:00", "17:30").Run();
        r.Figures.OutingMinutes.ShouldBe(30);
        r.Figures.LeaveMinutes.ShouldBe(60);
    }

    // 企微改单后新旧两张都已通过：无论先算哪张，都只按新单 2.5 小时计
    [Fact] public void Overlapping_Leaves_Count_The_Union_Whatever_The_Order()
    {
        for (var i = 0; i < 20; i++)
            Scenario(FX2()).Leave("08:00", "10:00").Leave("08:00", "10:30").Punches("10:30", "17:30").Run().Figures.LeaveMinutes.ShouldBe(150);
    }

    // 一次请假跨两天，每天按实际计、不起步：次日 08:00–08:30 只记 30 分钟，也不补时段
    [Fact] public void Leave_Spanning_Days_Counts_Actual_Minutes_Each_Day()
    {
        var next = Day.AddDays(1);
        var r = Scenario(FX2()).OnDate(next).LeaveHourly(Utc("16:30"), Utc("08:30", next)).Punches("08:45", "17:30").Run();
        r.Figures.LeaveMinutes.ShouldBe(30);
        r.Figures.LateMinutes.ShouldBe(15);
    }

    // 出差与外出是同一段时间的两种说法，只能有一张是真的，留痕让 HR 去撤单；出差、外出期间请假是常态，不提示；同类重叠另有提示，首尾相接不算重叠
    [Fact] public void Only_Trip_And_Outing_Overlapping_Leave_A_Cross_Kind_Warning()
    {
        var leaveAndOuting = Scenario(FX2()).Outing("09:00", "10:40").Leave("10:00", "11:00").Punches("08:00", "17:30").Run();
        leaveAndOuting.Warnings.ShouldNotContain(w => w.Code == WarningCodes.RequestKindOverlap);
        leaveAndOuting.Warnings.ShouldNotContain(w => w.Code == WarningCodes.RequestOverlap);

        Scenario(FX2()).Trip(DayPart.Morning).Outing("11:00", "13:00").Punches("08:00", "17:30").Run()
            .Warnings.ShouldContain(w => w.Code == WarningCodes.RequestKindOverlap);
        Scenario(FX2()).Outing("09:00", "10:00").Leave("10:00", "11:00").Punches("08:00", "17:30").Run()
            .Warnings.ShouldNotContain(w => w.Code == WarningCodes.RequestKindOverlap);
    }

    // 一段连续的假拆成两张单提交，假别不同也一样：算一次请假，合起来超过 1 小时就不抬，当天不会超过班次
    [Fact] public void Contiguous_Leaves_Are_One_Leave_For_The_Minimum()
    {
        Scenario(FX2()).Leave("08:00", "08:30").Leave("08:30", "17:30").Run().Figures.LeaveMinutes.ShouldBe(570);
        Scenario(FX2()).Rule(LeaveType.Annual, OneHourMinimum).Leave("08:00", "17:00", LeaveType.Annual).Leave("17:00", "17:30").Run().Figures.LeaveMinutes.ShouldBe(570);
    }

    [Fact] public void Afternoon_Leave_Split_At_The_End_Counts_Actual_Minutes()
    {
        var r = Scenario(FX2()).Leave("13:30", "17:00").Leave("17:00", "17:30").Punches("08:00", "13:30").Run();
        r.Figures.LeaveMinutes.ShouldBe(240);
        r.Figures.EarlyLeaveMinutes.ShouldBe(0);
    }

    // 中间只隔着段间休息也算相连：两张合起来 50 分钟，整串只抬一次，从整串结束往后补。
    // 起步记在整串最早那张上，并记下整串在班内的分钟，解释原因时才分得清「合算起步」与「空余时间不够」
    [Fact] public void Leaves_Across_The_Break_Are_Padded_Once_From_The_End_Of_The_Chain()
    {
        var r = Scenario(FX4()).Leave("11:20", "11:50").Leave("13:20", "13:40").Punches("08:00", "11:20", "13:50", "17:30").Run();
        r.Figures.LeaveMinutes.ShouldBe(60);
        r.Figures.LateMinutes.ShouldBe(0);
        r.Figures.AbsentMinutes.ShouldBe(0);
        r.AppliedRequests.Select(a => (a.RawMinutes, a.EffectiveMinutes, a.ChainMinutes)).ShouldBe(new[] { (30, 40, (int?)50), (20, 20, (int?)null) }, ignoreOrder: true);
    }

    // 自由班的半天假按整半天计，没有「整串在班内的分钟」可记
    [Fact] public void Free_Shift_Half_Days_Do_Not_Record_Chain_Minutes()
    {
        var r = For(FREE()).Ladder(null, null, null, null).Rule(LeaveType.Personal, OneHourMinimum).LeaveHalfDay(DayPart.Morning).LeaveHalfDay(DayPart.Afternoon).Run();
        r.AppliedRequests.ShouldAllBe(a => a.ChainMinutes == null);
    }

    // 相连的几张请假算一次请假，取整也按整串取一次：零头记在整串最早那张上，其余各张按实际。
    // 各张分别取整时，同一段假拆成几张单就会多算
    [Theory]
    [InlineData(0, 30, "09:10", "09:20", 30)]
    [InlineData(60, 30, "09:30", "09:50", 60)]
    [InlineData(60, 6, "09:30", "09:50", 60)]
    [InlineData(0, 6, "09:07", "09:10", 12)]
    public void Contiguous_Leaves_Are_Rounded_Once_As_A_Whole(int minimum, int step, string firstEnd, string secondEnd, int expected)
    {
        var rule = new LeaveRule(new DurationPolicy(minimum, step, RoundingMode.Up, true), LeaveDurationBasis.ScheduledWorkdays);
        var r = Scenario(FX2()).Rule(LeaveType.Personal, rule).Leave("09:00", firstEnd).Leave(firstEnd, secondEnd).Punches("08:00", "17:30").Run();
        r.Figures.LeaveMinutes.ShouldBe(expected);
        r.AppliedRequests.Count(a => a.EffectiveMinutes != a.RawMinutes).ShouldBe(1);
    }

    [Fact] public void Single_Leave_Has_No_Chain_Minutes()
    {
        var r = Scenario(FX2()).Leave("08:00", "08:30").Punches("09:00", "17:30").Run();
        r.AppliedRequests.Single().ChainMinutes.ShouldBeNull();
    }

    // 请假与其他申请不相连也可能把一天占满：抬出来的分钟只能用当天空着的班内时间
    [Fact] public void Minimum_Does_Not_Push_The_Day_Beyond_The_Shift()
    {
        var r = Scenario(FX2()).OutingPolicy(new DurationPolicy(0, 0, RoundingMode.Up, true)).Leave("08:00", "08:30").Outing("08:30", "17:30").Run();
        r.Figures.LeaveMinutes.ShouldBe(30);
        r.Figures.OutingMinutes.ShouldBe(540);
    }

    [Fact] public void Separate_Short_Leaves_Are_Still_Lifted()
    {
        var r = Scenario(FX2()).Leave("08:00", "08:30").Leave("15:30", "17:30").Punches("09:00", "15:30").Run();
        r.Figures.LeaveMinutes.ShouldBe(180);
        r.Figures.LateMinutes.ShouldBe(0);
    }
}
