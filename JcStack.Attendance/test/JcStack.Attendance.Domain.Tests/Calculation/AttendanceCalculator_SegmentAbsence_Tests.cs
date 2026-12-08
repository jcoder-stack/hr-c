using System;
using System.Linq;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>旷工按班段判：整段无卡才记旷工、只打一张卡只记缺卡、请假没盖满的缺口记旷工。案例来自 2026 年 6–8 月企微导出。</summary>
public class AttendanceCalculator_SegmentAbsence_Tests
{
    private static SegmentOutcome Seg(DayResult r, int i) => r.Segments[i];

    [Fact] public void S1_Single_Segment_CheckIn_Only_Is_Missing_CheckOut_Not_Absence()
    {
        // emp26 7/8：弹性单段班只打上班卡 08:51，企微记缺卡 1、旷工 0
        var r = For(FLR()).Punches("08:51").Run();
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.MissingCheckOut); r.Figures.AbsentMinutes.ShouldBe(0);
    }
    [Fact] public void S2_Two_Segments_Without_Any_Punch_Are_Whole_Day_Absence_Without_Missing_Flags()
    {
        // emp29 6/29：四段班整天无卡，企微记旷工 480、缺卡 0、旷工次数 2
        var r = For(FX4()).Run();
        r.Figures.AbsentMinutes.ShouldBe(480); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Absent);
        Seg(r, 0).Flags.ShouldBe(AttendanceIssueFlags.Absent); Seg(r, 1).Flags.ShouldBe(AttendanceIssueFlags.Absent);
    }
    [Fact] public void S3_Morning_CheckIn_Only_Afternoon_Empty_Is_Missing_Plus_Afternoon_Absence()
    {
        // emp22 7/4：四段班只打 08:00，企微记缺卡 1 + 旷工 260（下午整段）；夹具下午段是 250
        var r = For(FX4()).Punches("08:00").Run();
        Seg(r, 0).Flags.ShouldBe(AttendanceIssueFlags.MissingCheckOut); Seg(r, 0).AbsentMinutes.ShouldBe(0);
        Seg(r, 1).Flags.ShouldBe(AttendanceIssueFlags.Absent); Seg(r, 1).AbsentMinutes.ShouldBe(250);
        r.Figures.AbsentMinutes.ShouldBe(250); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.MissingCheckOut | AttendanceIssueFlags.Absent);
    }
    public static TheoryData<string, Func<CalculationScenario>, int> RequestsWithoutPunches => new()
    {
        // emp19 6/1：弹性班整天无卡，事假到 18:46、班到 19:00，企微记旷工 14。夹具 FLR 名义到 17:30，假到 17:16
        { "leave-short-of-end", () => For(FLR()).Leave("08:00", "17:16"), 14 },
        // emp05 6/30：事假恰好在段首 08:00 结束、当天无卡。企微记 240 是它的边角，按①记整段
        { "leave-ending-at-start", () => For(FX2()).LeaveHourly(Utc("08:00", Day.AddDays(-1)), Utc("08:00")), 570 },
        // 上午请假到 12:00、下午一张卡都没打：有申请不等于「当天有人」，下午按整段无卡记
        { "morning-leave", () => For(FX2()).LeaveHalfDay(DayPart.Morning), 330 },
        // 固定两段班上午 10:00–11:00 请假：上午段记 230 − 60 = 170，下午段整段 250
        { "fixed-interior-leave", () => For(FX4()).Leave("10:00", "11:00"), 420 },
        // 弹性班期望下班已减去请假 60 分，旷工 = 480 − 60，不是再扣一次
        { "flexible-interior-leave", () => For(FLR()).Leave("10:00", "11:00"), 420 },
        // 请假已折进期望下班，外出只有没重叠的 11:00–11:30 还要扣 → 480 − 60 − 30
        { "flexible-leave-overlapping-outing", () => For(FLR()).Leave("10:00", "11:00").Outing("10:30", "11:30"), 390 },
        // 四次卡弹性班：两段旷工合计 510 − 60
        { "flexible-four-punch-interior-leave", () => For(FL4()).Leave("10:00", "11:00"), 450 },
    };

    [Theory]
    [MemberData(nameof(RequestsWithoutPunches))]
    public void S4_Without_Punches_Only_The_Uncovered_Part_Of_The_Day_Is_Absent(string _, Func<CalculationScenario> scenario, int absent)
    {
        var r = scenario().Run();
        r.Figures.AbsentMinutes.ShouldBe(absent); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Absent);
        r.Segments.Sum(s => s.AbsentMinutes).ShouldBe(absent);
    }

    public static TheoryData<string, Func<CalculationScenario>, int> GapsNextToLeave => new()
    {
        // 固定班 08:00 进、13:00 出，13:30–16:45 请假，之后没回来：13:00–13:30、16:45–17:30 都是提前走
        { "fixed-after-leave", () => For(FX2()).Punches("08:00", "13:00").Leave("13:30", "16:45"), 75 },
        // 四段班下午 15:00 出、15:30–16:30 请假、假后没回：15:00–15:30、16:30–17:30
        { "fixed-two-segments", () => For(FX4()).Punches("08:00", "11:50", "13:20", "15:00").Leave("15:30", "16:30"), 90 },
        // 弹性班 12:20 出、13:30–16:45 请假、假后没回：隔着午休与请假，缺的 16:45–17:30 也是提前走
        { "flexible-after-afternoon-leave", () => For(FLR()).Punches("07:41", "12:20").Leave("13:30", "16:45"), 45 },
        // emp27 7/2：08:51 到、12:12 走、13:30–17:30 请假。晚到晚走应下班 18:21，差的 51 分记早退
        { "flexible-late-arrival", () => For(FLR()).Punches("08:51", "12:12").Leave("13:30", "17:30"), 51 },
        // 请假 10:00–11:00，10:30 在假中出、没再回来：跨过的半小时是批了的假，假后到应下班 17:30 的缺口记早退
        { "flexible-punch-inside-leave", () => For(FLR()).Leave("10:00", "11:00").Punches("08:00", "10:30"), 300 },
    };

    [Theory]
    [MemberData(nameof(GapsNextToLeave))]
    public void S10_A_Gap_Next_To_A_Leave_On_The_Checkout_Side_Is_Early_Leave(string _, Func<CalculationScenario> scenario, int early)
    {
        var r = scenario().Ladder(null, null, null, null).Run();
        r.Figures.EarlyLeaveMinutes.ShouldBe(early); r.Figures.AbsentMinutes.ShouldBe(0);
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.EarlyLeave);
    }

    [Fact] public void S11_Fixed_Gap_Before_Leave_Is_Lateness_That_The_Ladder_Converts()
    {
        // 固定 08:00 班，事假 09:00–10:00，09:32 才到：08:00–09:00 紧邻假前算迟到 60，生产阶梯 59/1 把它折成旷工 60——与企微的「旷工 60」同数
        var r = For(FX2()).Ladder(59, 1, null, null).Leave("09:00", "10:00").Punches("09:32", "17:30").Run();
        r.Figures.LateMinutes.ShouldBe(0); r.Figures.AbsentMinutes.ShouldBe(60); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Absent);
    }
    [Fact] public void S12_Flexible_Same_Shape_Is_Not_Late_Because_The_Start_Skips_The_Leave()
    {
        // emp24 7/28：弹性班同形态，起点被推到假后 10:00，09:32 到岗不迟到、不旷工（A10 已定）
        var r = For(FLR()).Leave("09:00", "10:00").Punches("09:32", "18:32").Run();
        r.Figures.LateMinutes.ShouldBe(0); r.Figures.AbsentMinutes.ShouldBe(0); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }
}
