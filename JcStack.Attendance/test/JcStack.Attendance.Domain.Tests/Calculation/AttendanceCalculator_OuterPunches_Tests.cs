using System;
using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>多段班缺中间卡时按首末卡计工时：首段上班卡与末段下班卡都在，中间缺的卡按班段边界补齐来算工时，缺卡照记、不记旷工。</summary>
public class AttendanceCalculator_OuterPunches_Tests
{
    private const AttendanceIssueFlags In = AttendanceIssueFlags.MissingCheckIn;
    private const AttendanceIssueFlags Out = AttendanceIssueFlags.MissingCheckOut;

    public static TheoryData<string, Func<CalculationScenario>, int, AttendanceIssueFlags, int> Cases => new()
    {
        // 两段班只打首末两张：上午 230 + 下午 250，两张中间卡都记缺卡
        { "only-outer", () => For(FX4()).Punches("08:00", "17:30"), 480, In | Out, 0 },
        // 只缺下午上班卡：下午从段首算起
        { "missing-afternoon-in", () => For(FX4()).Punches("08:00", "11:50", "17:30"), 480, In, 0 },
        // 只缺上午下班卡：上午算到段末
        { "missing-morning-out", () => For(FX4()).Punches("08:00", "13:20", "17:30"), 480, Out, 0 },
        // 三段班中间那段一张卡都没有：照算工时、记缺卡，不记旷工
        { "middle-segment-empty", () => For(FX3()).Punches("08:00", "17:30"), 480, In | Out, 0 },
        // 首卡迟到照判，工时从实际到岗起算
        { "late-first-punch", () => For(FX4()).Punches("08:20", "17:30"), 460, In | Out | AttendanceIssueFlags.Late, 0 },
        // 末段下班卡没有：不是缺中间卡，下午照旧整段旷工、上午缺下班卡不计工时
        { "no-last-out", () => For(FX4()).Punches("08:00"), 0, Out | AttendanceIssueFlags.Absent, 250 },
        // 首段上班卡没有：同样不适用
        { "no-first-in", () => For(FX4()).Punches("17:30"), 0, In | AttendanceIssueFlags.Absent, 230 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Missing_Middle_Punches_Are_Filled_By_Segment_Bounds_When_Enabled(string _, Func<CalculationScenario> scenario, int work, AttendanceIssueFlags flags, int absent)
    {
        var r = scenario().WorkByOuterPunches().Run();
        r.Figures.TotalWorkMinutes.ShouldBe(work); r.Figures.IssueFlags.ShouldBe(flags); r.Figures.AbsentMinutes.ShouldBe(absent);
    }

    [Fact]
    public void Overtime_After_The_Shift_Counts_From_The_Filled_Last_Segment()
    {
        // 末段缺上班卡、下班打到 20:00：17:30 起算的加班照样有 2.5 小时，正班仍是 480
        var r = For(FX4()).Overtime("17:30", 30, RoundingMode.Down).Punches("08:00", "20:00").WorkByOuterPunches().Run();
        r.Figures.TotalWorkMinutes.ShouldBe(480); r.Figures.OvertimeMinutes.ShouldBe(150);
    }

    [Fact]
    public void Without_The_Setting_Segments_Missing_A_Punch_Count_No_Work()
    {
        var r = For(FX4()).Punches("08:00", "17:30").Run();
        r.Figures.TotalWorkMinutes.ShouldBe(0); r.Figures.IssueFlags.ShouldBe(In | Out);
    }
}
