using System;
using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>有打卡但缺卡的班段照算工时：固定班里只有上班卡或下班卡一张的班段，缺的那张按班段边界补齐来算工时，缺卡照记、不记旷工；一张卡都没有的班段不补。</summary>
public class AttendanceCalculator_OnePunch_Tests
{
    private const AttendanceIssueFlags In = AttendanceIssueFlags.MissingCheckIn;
    private const AttendanceIssueFlags Out = AttendanceIssueFlags.MissingCheckOut;
    private const AttendanceIssueFlags Late = AttendanceIssueFlags.Late;
    private const AttendanceIssueFlags Early = AttendanceIssueFlags.EarlyLeave;
    private const AttendanceIssueFlags Absent = AttendanceIssueFlags.Absent;

    // 夹具阶梯：迟到 / 早退超过 30 分钟按 60 分钟一档折成旷工
    public static TheoryData<string, Func<CalculationScenario>, int, AttendanceIssueFlags, int, int, int> Cases => new()
    {
        // 只打上班卡：算到班末 17:30
        { "only-in", () => For(FX2()).Punches("08:00"), 570, Out, 0, 0, 0 },
        // 只打下班卡：从班首 08:00 算起
        { "only-out", () => For(FX2()).Punches("17:30"), 570, In, 0, 0, 0 },
        // 上班卡迟到照判，迟到的 20 分钟不进工时
        { "late-in", () => For(FX2()).Punches("08:20"), 550, Out | Late, 20, 0, 0 },
        // 下班卡早退照判，早退的 20 分钟不进工时
        { "early-out", () => For(FX2()).Punches("17:10"), 550, In | Early, 0, 20, 0 },
        // 迟到折成旷工的：没到岗的 69 分钟照样不进工时，旷工照阶梯记 120
        { "late-folded", () => For(FX2()).Punches("09:09"), 501, Out | Absent, 0, 0, 120 },
        // 午休照旧不计
        { "lunch", () => For(OFFICE9()).Punches("09:00"), 480, Out, 0, 0, 0 },
        // 一张卡都没有：照旧整段旷工
        { "no-punch", () => For(FX2()), 0, Absent, 0, 0, 570 },
        // 弹性班不适用
        { "flexible", () => For(FL()).Punches("08:30"), 0, Out, 0, 0, 0 },
        // 多段班两段各一张卡：两段都补
        { "multi-outer", () => For(FX4()).Punches("08:00", "17:30"), 480, In | Out, 0, 0, 0 },
        // 多段班上午齐全、下午只有上班卡：下午算到段末
        { "multi-last-out-missing", () => For(FX4()).Punches("08:00", "11:50", "13:20"), 480, Out, 0, 0, 0 },
        // 多段班下午齐全、上午只有下班卡：上午从段首算起
        { "multi-first-in-missing", () => For(FX4()).Punches("11:50", "13:20", "17:30"), 480, In, 0, 0, 0 },
        // 多段班全天只有一张卡：有卡的上午照算，一张卡都没有的下午照旧旷工
        { "multi-one-punch", () => For(FX4()).Punches("08:00"), 230, Out | Absent, 0, 0, 250 },
        // 多段班单卡的那段迟到：迟到照判、不进工时
        { "multi-late", () => For(FX4()).Punches("08:00", "11:50", "13:40"), 460, Out | Late, 20, 0, 0 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Segment_With_One_Punch_Counts_Work_Up_To_Its_Bounds_When_Enabled(string _, Func<CalculationScenario> scenario, int work, AttendanceIssueFlags flags, int late, int early, int absent)
    {
        var r = scenario().WorkByOnePunch().Run();
        r.Figures.TotalWorkMinutes.ShouldBe(work); r.Figures.IssueFlags.ShouldBe(flags);
        r.Figures.LateMinutes.ShouldBe(late); r.Figures.EarlyLeaveMinutes.ShouldBe(early); r.Figures.AbsentMinutes.ShouldBe(absent);
    }

    [Theory]
    // 单段班只有一张卡
    [InlineData(false, "08:00")]
    // 多段班下午只有上班卡：齐全的上午照算，下午不计
    [InlineData(true, "08:00", "11:50", "13:20")]
    public void Without_The_Setting_A_Segment_With_One_Punch_Counts_No_Work(bool multiSegment, params string[] punches)
    {
        var r = For(multiSegment ? FX4() : FX2()).Punches(punches).Run();
        r.Figures.TotalWorkMinutes.ShouldBe(multiSegment ? 230 : 0); r.Figures.IssueFlags.ShouldBe(Out);
    }

    [Fact]
    public void Excused_Day_Without_Any_Punch_Gets_The_Scheduled_Work()
    {
        var r = For(FX2()).Excuse(Absent).WorkByOnePunch().Run();
        r.Figures.TotalWorkMinutes.ShouldBe(r.Figures.ScheduledMinutes); r.Figures.AbsentMinutes.ShouldBe(0);
    }

    [Fact]
    public void Overtime_After_The_Shift_Counts_From_The_Filled_Shift_Start()
    {
        // 缺上班卡、下班打到 20:00：17:30 起算的加班照样有 2.5 小时，正班仍是 570
        var r = For(FX2()).Overtime("17:30", 30, RoundingMode.Down).Punches("20:00").WorkByOnePunch().Run();
        r.Figures.TotalWorkMinutes.ShouldBe(570); r.Figures.OvertimeMinutes.ShouldBe(150);
    }
}
