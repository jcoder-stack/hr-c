using System;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>按时刻申请的请假，开始或结束时刻落在班内、不在整点半点也不在班次分界上，只做标记，核算数字不变。</summary>
public class AttendanceCalculator_FragmentedLeave_Tests
{
    private static readonly DurationPolicy Actual = new(0, 0, RoundingMode.Up, true);
    private static readonly LeaveRule ActualRule = new(Actual, LeaveDurationBasis.ScheduledWorkdays);
    private static readonly LeaveRule OneHourMinimum = new(new DurationPolicy(60, 0, RoundingMode.Up, true), LeaveDurationBasis.ScheduledWorkdays);

    private static CalculationScenario Scenario(Shift shift, LeaveRule? rule = null)
        => For(shift).Ladder(null, null, null, null).Rule(LeaveType.Personal, rule ?? ActualRule);

    [Fact] public void Fragmented_Leave_Is_Flagged_And_Keeps_Figures()
    {
        var r = Scenario(FX2()).Leave("09:00", "09:59").Punches("09:59", "17:30").Run();
        var a = r.AppliedRequests.ShouldHaveSingleItem();
        a.FragmentedTime.ShouldBeTrue();
        (a.RawMinutes, a.EffectiveMinutes).ShouldBe((59, 59));
        r.Figures.LeaveMinutes.ShouldBe(59);
        r.Figures.LateMinutes.ShouldBe(60);
        r.Figures.EarlyLeaveMinutes.ShouldBe(0);
        r.Figures.AbsentMinutes.ShouldBe(0);
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Late);
    }

    public static TheoryData<string, Func<DayResult>> NotFragmented => new()
    {
        // 零碎的一头在班外：落在班外的分钟不计入，不影响计入就不标
        { "end-after-shift", () => Scenario(FX2()).Leave("08:00", "17:31").Run() },
        { "start-before-shift", () => Scenario(FX2()).Leave("07:55", "17:30").Run() },
        // 午休里的零碎时刻同样不影响计入
        { "inside-lunch", () => Scenario(FLR()).Leave("12:10", "14:00").Punches("08:00", "17:30").Run() },
        { "segment-start", () => Scenario(FX4()).Leave("13:20", "17:30").Run() },
        { "segment-end", () => Scenario(FX4()).Leave("08:00", "11:50").Run() },
        // 到岗 08:20 时应走时刻是 17:50：它是当天时间轴的分界；若仍按名义时间轴判，17:50 会落在班内被误标
        { "anchored-expected-end", () => Scenario(FLR()).Leave("17:00", "17:50").Punches("08:20", "17:00").Run() },
        { "half-day", () => Scenario(FX2()).LeaveHalfDay(DayPart.Morning).Run() },
        { "outing", () => Scenario(FX2()).Outing("09:00", "09:59").Run() },
    };

    [Theory]
    [MemberData(nameof(NotFragmented))]
    public void Edges_That_Do_Not_Change_What_Is_Counted_Are_Not_Flagged(string _, Func<DayResult> run)
        => run().AppliedRequests.Single().FragmentedTime.ShouldBeFalse();

    [Fact] public void Flexible_Shift_Fragmented_Edge_Flagged()
    {
        var r = Scenario(FLR()).Leave("16:50", "18:00").Punches("08:00", "16:50").Run();
        r.AppliedRequests.Single().FragmentedTime.ShouldBeTrue();
    }

    [Fact] public void Fragmented_With_Minimum_Both_Reasons()
    {
        var r = Scenario(FX2(), OneHourMinimum).Leave("09:00", "09:31").Punches("09:31", "17:30").Run();
        var a = r.AppliedRequests.Single();
        a.FragmentedTime.ShouldBeTrue();
        (a.RawMinutes, a.EffectiveMinutes).ShouldBe((31, 60));
        RequestAdjustment.Explain(a.RawMinutes, a.EffectiveMinutes, OneHourMinimum.Duration, a.ChainMinutes, a.FragmentedTime)!.Reasons
            .ShouldBe(new[] { RequestAdjustmentReason.FragmentedTime, RequestAdjustmentReason.Minimum });
    }
}
