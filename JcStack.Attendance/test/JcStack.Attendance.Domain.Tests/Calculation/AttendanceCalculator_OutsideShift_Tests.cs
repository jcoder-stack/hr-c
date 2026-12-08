using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>口径开了「班外照单据计入」的假别：落在一天内的请假，单据在上班前、下班后的部分照单据时刻计入；午休与段间休息照扣，跨天的单不变。
/// FX4 是 08:00–11:50、13:20–17:30 两段。</summary>
public class AttendanceCalculator_OutsideShift_Tests
{
    private static LeaveRule Rule(bool countOutside) => new(new DurationPolicy(0, 0, RoundingMode.Up, true, CountOutsideShift: countOutside), LeaveDurationBasis.ScheduledWorkdays);

    private static CalculationScenario Scenario(bool countOutside) => For(FX4()).Ladder(null, null, null, null).Rule(LeaveType.Personal, Rule(countOutside));

    [Theory]
    // 下班后 17:30–18:30 照单据计入
    [InlineData("16:30", "18:30", true, 120, 60)]
    // 上班前 07:30–08:00 照单据计入
    [InlineData("07:30", "09:00", true, 90, 30)]
    // 跨段间休息 11:50–13:20：休息照扣，没有班外部分
    [InlineData("11:00", "14:00", true, 90, 0)]
    // 开关关闭：班外不计
    [InlineData("16:30", "18:30", false, 60, 0)]
    // 整天的假写到 19:30：班内已满一天工时 480，班外不再加
    [InlineData("08:00", "19:30", true, 480, 0)]
    public void Outside_Shift_Minutes_Count_Only_When_Configured(string from, string to, bool countOutside, int effective, int outside)
    {
        var a = Scenario(countOutside).Leave(from, to).Punches("08:00", "11:50", "13:20", "17:30").Run().AppliedRequests.ShouldHaveSingleItem();

        (a.RawMinutes, a.EffectiveMinutes, a.OutsideShiftMinutes).ShouldBe((effective, effective, outside));
    }

    // 起步 60 分钟：17:10–18:10 班内 20 分、班外 40 分，整张单 60 分已够起步，不再抬
    [Fact]
    public void Outside_Minutes_Count_Toward_The_Minimum()
    {
        var rule = new LeaveRule(new DurationPolicy(60, 0, RoundingMode.Up, true, CountOutsideShift: true), LeaveDurationBasis.ScheduledWorkdays);
        var a = For(FX4()).Ladder(null, null, null, null).Rule(LeaveType.Personal, rule).Leave("17:10", "18:10").Punches("08:00", "11:50", "13:20", "17:10").Run().AppliedRequests.Single();

        (a.RawMinutes, a.EffectiveMinutes, a.OutsideShiftMinutes).ShouldBe((60, 60, 40));
    }

    // 起步 60、每 6 分钟向上取整（企微申报时长的 0.1 小时）：取整按班内加班外的整张单取一次，不是班内取整后再原样加班外
    [Theory]
    // 班内 240 + 班外 10 = 250 → 252（4.2 小时），不是 4.17
    [InlineData("13:30", "17:40", 252, 10)]
    // 班内 60 + 班外 12 = 72，已是整步
    [InlineData("16:30", "17:42", 72, 12)]
    // 班内 10 + 班外 10 = 20：起步抬到 60，比取整的 24 多
    [InlineData("17:20", "17:40", 60, 10)]
    public void Rounding_Applies_To_In_Shift_And_Outside_Together(string from, string to, int effective, int outside)
    {
        var rule = new LeaveRule(new DurationPolicy(60, 6, RoundingMode.Up, true, CountOutsideShift: true), LeaveDurationBasis.ScheduledWorkdays);
        var a = For(FX4()).Ladder(null, null, null, null).Rule(LeaveType.Personal, rule).Leave(from, to).Punches("08:00", "11:50", "13:20", from).Run().AppliedRequests.Single();

        (a.EffectiveMinutes, a.OutsideShiftMinutes).ShouldBe((effective, outside));
    }

    [Fact]
    public void Whole_Request_Rounding_Is_Explained_As_Rounding()
        => RequestAdjustment.Explain(250, 252, new DurationPolicy(60, 6, RoundingMode.Up, true, CountOutsideShift: true), outsideShiftMinutes: 10)!.Reasons
            .ShouldBe(new[] { RequestAdjustmentReason.Rounding, RequestAdjustmentReason.OutsideShift });

    [Fact]
    public void Outside_Shift_Is_Explained_From_The_Recorded_Minutes()
        => RequestAdjustment.Explain(120, 120, Rule(true).Duration, outsideShiftMinutes: 60)!.Reasons.ShouldBe(new[] { RequestAdjustmentReason.OutsideShift });

    [Fact]
    public void Leave_Spanning_Days_Is_Not_Extended()
        => Scenario(true).LeaveHourly(Utc("16:30"), Utc("1.09:00")).Run().AppliedRequests.Single().OutsideShiftMinutes.ShouldBe(0);
}
