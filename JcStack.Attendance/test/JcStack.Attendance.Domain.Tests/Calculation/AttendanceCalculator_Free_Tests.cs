using System;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public class AttendanceCalculator_Free_Tests
{
    private const AttendanceIssueFlags BothMissing = AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut;

    [Theory]
    [InlineData("", 0, BothMissing, 0)]
    [InlineData("09:12", 0, AttendanceIssueFlags.MissingCheckOut, 0)]              // 只有一张卡算进卡
    [InlineData("09:12,16:47", 455, AttendanceIssueFlags.None, 0)]                 // 首末卡之间计工时，不判迟到早退
    [InlineData("09:00,12:00,13:00,15:30", 390, AttendanceIssueFlags.None, 2)]     // 中间卡不用
    [InlineData("07:00,20:00", 480, AttendanceIssueFlags.None, 0)]                 // 正班以应出勤（标准工作日）封顶
    public void FR1_Work_Runs_From_The_First_To_The_Last_Punch(string punches, int work, AttendanceIssueFlags flags, int unused)
    {
        var r = For(FREE()).Punches(punches.Split(',', StringSplitOptions.RemoveEmptyEntries)).Run();
        r.Figures.TotalWorkMinutes.ShouldBe(work); r.Figures.IssueFlags.ShouldBe(flags);
        r.Figures.LateMinutes.ShouldBe(0); r.Figures.EarlyLeaveMinutes.ShouldBe(0); r.Figures.AbsentMinutes.ShouldBe(0); r.Figures.ScheduledMinutes.ShouldBe(480);
        r.Warnings.Any(w => w.Code == WarningCodes.UnusedPunches).ShouldBe(unused > 0);
        if (punches.Length > 0) r.Segments.Single().CheckInUtc.ShouldBe(Utc(punches[..5]));
    }

    [Theory]
    [InlineData(false, 0, AttendanceIssueFlags.MissingCheckOut)]   // 没配窗口按自然日切：零点后的下班卡落到次日
    [InlineData(true, 480, AttendanceIssueFlags.None)]             // 配了一天从 06:00 起：`emp14` 2026-10-19 07:09 上、次日 00:10 下，正班封顶
    public void FR8_A_Configured_Window_Keeps_A_Checkout_Past_Midnight_On_The_Day(bool configured, int work, AttendanceIssueFlags flags)
    {
        var shift = FREE();
        if (configured) shift.SetPunchWindow(TimeSpan.FromHours(6), TimeSpan.FromHours(30));

        var r = For(shift).Punches("07:09", "1.00:10").Run();

        r.Figures.TotalWorkMinutes.ShouldBe(work);
        r.Figures.IssueFlags.ShouldBe(flags);
    }

    [Fact] public void FR5_Rest_Day() { var r = For(FREE()).AsKind(DayKind.RestDay).Punches("09:00", "18:00").Run(); r.Segments.ShouldBeEmpty(); r.Figures.PunchCount.ShouldBe(2); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); }
    [Fact] public void FR6_Leave_Reduces_Work_And_Counts() { var r = For(FREE()).Leave("09:00", "12:00").Punches("13:00", "18:00").Run(); r.Figures.TotalWorkMinutes.ShouldBe(300); r.Figures.LeaveMinutes.ShouldBe(180); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); }
    // 自由打卡班出差按自然日半天计，出差期间请了假，出差只记当天扣掉请假后剩下的时长
    [Theory]
    [InlineData("08:00", "17:30", 480, 0)]
    [InlineData("10:00", "11:00", 60, 420)]
    public void FR11_Leave_Within_A_Trip_Leaves_The_Trip_The_Rest_Of_The_Day(string from, string to, int leave, int trip)
    {
        var r = For(FREE()).TripWholeDay().Leave(from, to).Run();
        r.Figures.LeaveMinutes.ShouldBe(leave);
        r.Figures.BusinessTripMinutes.ShouldBe(trip);
    }
    // 自由打卡班没有上下班时刻，跨天请假的首日、末日该截到几点无从得知：数字照现行算法计，留痕交 HR 人工核对（`emp17` 2026-10-19 13:30 起的五天事假，当天上午打过卡）。
    // 当天没打卡的也标：没打卡只说明人没来，不说明这天该按整天还是半天请假计
    [Theory]
    [InlineData(true, "08:19,12:24", "13:30", "1.18:30", true, 480)]      // 首日下午才开始，上午来过
    [InlineData(true, "08:19,12:24", "-1.13:30", "18:30", true, 480)]     // 末日傍晚结束，当天来过
    [InlineData(true, "", "13:30", "1.18:30", true, 480)]                 // 首日没打卡也标
    [InlineData(true, "08:19,12:24", "-1.13:30", "1.18:30", false, 480)]  // 中间整天被覆盖，没有歧义
    [InlineData(true, "08:19,12:24", "13:30", "18:30", false, 300)]       // 当天的单自带结束时刻
    [InlineData(false, "08:19,12:24", "13:30", "1.18:30", false, 240)]    // 固定班由班段截断
    public void FR12_A_Leave_Running_Across_Days_Is_Marked_On_Its_Partial_Days(bool free, string punches, string from, string to, bool marked, int leave)
    {
        var r = For(free ? FREE() : FX2()).Leave(from, to).Punches(punches.Split(',', StringSplitOptions.RemoveEmptyEntries)).Run();
        r.Warnings.Any(w => w.Code == WarningCodes.FreeShiftCrossDayLeave).ShouldBe(marked);
        r.Figures.LeaveMinutes.ShouldBe(leave);
    }

    [Fact] public void FR7_Issues_Disabled_Keeps_Segment_Flags() { var r = For(FREE()).WithoutIssues().Run(); r.Segments.Single().Flags.ShouldBe(BothMissing); r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); }
    // 半天假勤只打一张卡属于缺卡（HR 2026-09-25）：半天假勤不豁免打卡，只有全天假勤才豁免
    [Fact] public void FR10_Only_A_Whole_Day_Request_Excuses_The_Punches()
    {
        var trip = For(FREE()).TripWholeDay().Run();
        trip.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None); trip.Figures.TotalWorkMinutes.ShouldBe(0);
        For(FREE()).Leave("08:00", "17:30").Run().Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);

        var afternoonTrip = For(FREE()).Trip(DayPart.Afternoon).Punches("08:17").Run();
        afternoonTrip.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.MissingCheckOut); afternoonTrip.Segments.Single().CheckInUtc.ShouldBe(Utc("08:17"));
        For(FREE()).Trip(DayPart.Morning).Run().Figures.IssueFlags.ShouldBe(BothMissing);
    }

    // 正班封顶到应出勤减去请假，多出的在岗只在开了加班统计时记加班，且是封顶之后再算
    [Theory]
    [InlineData(false, null, "08:00,20:00", 480, 0)]                // 没开加班：多出的 4 小时不算
    [InlineData(true, null, "08:00,20:00", 480, 240)]               // 开了加班：封顶后多出的 4 小时
    [InlineData(true, null, "08:00,18:50", 480, 150)]               // 多出 170 分钟，按 30 分钟向下取整
    [InlineData(true, null, "09:00,16:00", 420, 0)]                 // 不满应出勤没有加班
    [InlineData(false, "09:00-12:00", "08:00,20:00", 300, 0)]       // 请假 3 小时占应出勤，正班封顶到 5 小时
    [InlineData(true, "09:00-12:00", "08:00,20:00", 300, 240)]      // 在岗 9 小时，正班 5 小时，加班 4 小时
    public void FR13_Regular_Work_Is_Capped_And_Only_The_Rest_Counts_As_Overtime(bool overtime, string? leave, string punches, int work, int overtimeMinutes)
    {
        var s = For(FREE());
        // 自由打卡班不配加班起算时刻
        if (overtime) { s = s.Overtime("18:00", 30, RoundingMode.Down); s.Shift.SetOvertimeStartTime(null); }
        if (leave != null) s = s.Leave(leave[..5], leave[6..]);
        var r = s.Punches(punches.Split(',')).Run();
        r.Figures.TotalWorkMinutes.ShouldBe(work);
        r.Figures.OvertimeMinutes.ShouldBe(overtimeMinutes);
        r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.OvertimeStartMissing);
    }
}
