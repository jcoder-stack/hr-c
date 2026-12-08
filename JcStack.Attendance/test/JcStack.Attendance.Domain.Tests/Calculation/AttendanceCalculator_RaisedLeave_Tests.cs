using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>请假多计的分钟（取整进位、起步抬高）让当天合计超过应出勤时，从工时里扣，请假时长与判罚不变。
/// 请假口径：1 小时起步、6 分钟向上取整。FX4 是 08:00–11:50、13:20–17:30 两段，应出勤 480。</summary>
public class AttendanceCalculator_RaisedLeave_Tests
{
    private static LeaveRule Rule(bool countOutside = false) => new(new DurationPolicy(60, 6, RoundingMode.Up, true, CountOutsideShift: countOutside), LeaveDurationBasis.ScheduledWorkdays);

    private static CalculationScenario Scenario(Shift shift, bool deduct = true, bool countOutside = false)
    {
        var s = For(shift).Ladder(null, null, null, null).Rule(LeaveType.Personal, Rule(countOutside));
        return deduct ? s.DeductRaisedLeave() : s;
    }

    [Theory]
    [InlineData(false, 230)]
    [InlineData(true, 228)]
    public void Rounded_Up_Minutes_Come_Out_Of_Work_Only_When_Enabled(bool deduct, int work)
    {
        var r = Scenario(FX4(), deduct).Leave("13:20", "17:30").Punches("08:00", "11:50").Run();
        (r.Figures.TotalWorkMinutes, r.Figures.LeaveMinutes).ShouldBe((work, 252));
        r.Warnings.Count(w => w.Code == WarningCodes.RaisedLeaveDeducted).ShouldBe(deduct ? 1 : 0);
    }

    // 迟到参与比较、本身不改：迟到 10 分钟的人正好比不迟到的少 10 分钟工时
    [Fact] public void Late_Minutes_Do_Not_Absorb_The_Deduction()
    {
        var r = Scenario(FX4()).Leave("13:20", "17:30").Punches("08:10", "11:50").Run();
        (r.Figures.TotalWorkMinutes, r.Figures.LateMinutes, r.Figures.LeaveMinutes).ShouldBe((218, 10, 252));
    }

    // 班次开头、中间的短假，抬出来的时段已经不算工时，不重复扣；下班前的短假没有时段可补，从工时里扣
    [Theory]
    [InlineData("09:00", "09:30")]
    [InlineData("17:00", "17:30")]
    public void Minimum_Is_Taken_Out_Exactly_Once(string from, string to)
    {
        var r = Scenario(FX4()).Leave(from, to).Punches("08:00", "11:50", "13:20", "17:30").Run();
        (r.Figures.TotalWorkMinutes, r.Figures.LeaveMinutes, r.Figures.EarlyLeaveMinutes).ShouldBe((420, 60, 0));
    }

    // 班外照单据计入的分钟不占应出勤：16:30–18:37 计 127 → 132，班内只有 60 分钟，没有占到工时的进位是 5 分钟
    [Fact] public void Minutes_Outside_The_Shift_Are_Not_Counted_As_Excess()
    {
        var r = Scenario(FX4(), countOutside: true).Leave("16:30", "18:37").Punches("08:00", "11:50", "13:20", "16:30").Run();
        (r.Figures.TotalWorkMinutes, r.Figures.LeaveMinutes).ShouldBe((415, 132));
    }

    // 容忍内早走的空当够放下进位，合计没超，不扣
    [Fact] public void Nothing_Is_Deducted_When_The_Day_Still_Fits()
    {
        var r = Scenario(FX4(tolerance: 10)).Leave("13:20", "17:30").Punches("08:05", "11:50").Run();
        (r.Figures.TotalWorkMinutes, r.Figures.LeaveMinutes, r.Figures.LateMinutes).ShouldBe((225, 252, 0));
        r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.RaisedLeaveDeducted);
    }

    // 相连的两张单按整串取整一次，也只扣一次
    [Fact] public void A_Chain_Is_Deducted_Once()
    {
        var r = Scenario(FX4()).Leave("13:20", "15:25").Leave("15:25", "17:30").Punches("08:00", "11:50").Run();
        (r.Figures.TotalWorkMinutes, r.Figures.LeaveMinutes).ShouldBe((228, 252));
    }

    // 合计超出但不是请假多计造成的，不扣：外出单按半小时取整多出来的分钟
    [Fact] public void Excess_From_Other_Requests_Is_Left_Alone()
    {
        var r = Scenario(FX4()).OutingPolicy(new DurationPolicy(0, 30, RoundingMode.Up, true)).Outing("09:00", "09:10").Punches("08:00", "11:50", "13:20", "17:30").Run();
        r.Figures.TotalWorkMinutes.ShouldBe(480);
    }

    [Fact] public void Presumed_Present_Keeps_Full_Work()
    {
        Scenario(FX4()).PresumedPresent().Leave("13:20", "17:30").Run().Figures.TotalWorkMinutes.ShouldBe(480);
    }

    // 班内起算加班：加班分钟不变，只从正班里扣
    [Fact] public void Overtime_Is_Not_Touched()
    {
        var baseline = Scenario(FX4(), deduct: false).Overtime("11:00", 1, RoundingMode.Down).Leave("13:20", "17:30").Punches("08:00", "11:50").Run();
        var r = Scenario(FX4()).Overtime("11:00", 1, RoundingMode.Down).Leave("13:20", "17:30").Punches("08:00", "11:50").Run();
        r.Figures.OvertimeMinutes.ShouldBe(baseline.Figures.OvertimeMinutes);
        r.Figures.TotalWorkMinutes.ShouldBe(baseline.Figures.TotalWorkMinutes - 2);
    }

    // 以文员为准取文员的数
    [Fact] public void Clerk_Override_Wins()
    {
        var input = Scenario(FX4()).Leave("13:20", "17:30").Punches("08:00", "11:50").Build()
            with { ClerkOverride = new ClerkDayOverride(3.9m, Settlement.ClerkMarks.None, 0m, System.Guid.NewGuid()) };
        AttendanceCalculator.Calculate(input).Figures.TotalWorkMinutes.ShouldBe(234);
    }
}
