using System;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>加班 = 在岗时段 ∩ 起算时刻以后；起算早于下班时班内那部分从正班扣出。按当天日类型那行规则的取整方式与单位取整、再按日上限封顶。</summary>
public class AttendanceCalculator_Overtime_Tests
{
    public static TheoryData<string, Func<CalculationScenario>, int, int> Workdays => new()
    {
        { "day-after-floor", () => For(FX4()).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", "11:50", "13:20", "20:40"), 120, 480 },
        { "day-under-one-step", () => For(FX2()).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", "18:40"), 0, 570 },
        { "day-no-rounding", () => For(FX2()).Overtime("18:15", 0, RoundingMode.Down).Punches("08:00", "20:40"), 145, 570 },
        // 打卡窗口放到次日 04:00，23:00 的下班卡才落得进当天
        { "daily-cap", () => For(FX2().SetPunchWindow(TimeSpan.FromHours(4), TimeSpan.FromHours(28))).Overtime("18:15", 30, RoundingMode.Down, 120).Punches("08:00", "23:00"), 120, 570 },
        { "night-in-shift", () => For(NIGHT()).Overtime("1.06:00", 30, RoundingMode.Down).Punches("19:58", "1.02:01", "1.03:57", "1.08:02"), 120, 480 },
        // 早退照判；班内起算后的 80 分钟从正班扣出，加班取整为 60
        { "night-early-leave", () => For(NIGHT()).Overtime("1.06:00", 30, RoundingMode.Down).Punches("19:58", "1.02:01", "1.03:57", "1.07:20"), 60, 480 },
        // 缺下班卡本来就不计工时
        { "missing-checkout", () => For(FX2()).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00"), 0, 0 },
        // 起算落在段间休息里：只算 13:20–17:30 的 250 分钟，正班扣掉同样的 250
        { "start-inside-lunch", () => For(FX4()).Overtime("12:00", 30, RoundingMode.Down).Punches("08:00", "11:50", "13:20", "17:30"), 240, 230 },
    };

    [Theory]
    [MemberData(nameof(Workdays))]
    public void Workday_Overtime(string scenario, Func<CalculationScenario> build, int overtime, int work)
    {
        var r = build().Run();
        r.Figures.OvertimeMinutes.ShouldBe(overtime, scenario);
        r.Figures.TotalWorkMinutes.ShouldBe(work, scenario);
    }

    [Theory]
    [InlineData(RoundingMode.Up, 125, 180)]
    [InlineData(RoundingMode.Nearest, 125, 120)]
    [InlineData(RoundingMode.Down, 125, 120)]
    [InlineData(RoundingMode.Up, 150, 180)]
    [InlineData(RoundingMode.Nearest, 150, 180)]
    [InlineData(RoundingMode.Down, 150, 120)]
    [InlineData(RoundingMode.Up, 89, 120)]
    [InlineData(RoundingMode.Nearest, 89, 60)]
    [InlineData(RoundingMode.Down, 89, 60)]
    [InlineData(RoundingMode.Up, 90, 120)]
    [InlineData(RoundingMode.Nearest, 90, 120)]
    [InlineData(RoundingMode.Down, 90, 60)]
    [InlineData(RoundingMode.Up, 0, 0)]
    [InlineData(RoundingMode.Nearest, 0, 0)]
    [InlineData(RoundingMode.Down, 0, 0)]
    [InlineData(RoundingMode.Nearest, 29, 0)]
    [InlineData(RoundingMode.Nearest, 30, 60)]
    public void Rounding_Mode_Applies_To_The_Day_Total(RoundingMode mode, int raw, int expected)
    {
        var checkOut = TimeSpan.FromHours(18.25).Add(TimeSpan.FromMinutes(raw));
        var r = For(FX2()).Overtime("18:15", 60, mode).Punches("08:00", checkOut.ToString(@"hh\:mm")).Run();

        r.Figures.OvertimeMinutes.ShouldBe(expected);
    }

    [Theory]
    [InlineData(RoundingMode.Nearest, 220, 222)]
    [InlineData(RoundingMode.Nearest, 218, 216)]
    [InlineData(RoundingMode.Nearest, 219, 222)]
    [InlineData(RoundingMode.Nearest, 3, 6)]
    [InlineData(RoundingMode.Nearest, 2, 0)]
    [InlineData(RoundingMode.Down, 220, 216)]
    public void One_Decimal_Step_Rounds_To_Tenths_Of_An_Hour(RoundingMode mode, int raw, int expected)
    {
        var checkOut = TimeSpan.FromHours(18.25).Add(TimeSpan.FromMinutes(raw));
        var r = For(FX2().SetPunchWindow(TimeSpan.FromHours(4), TimeSpan.FromHours(28))).Overtime("18:15", 6, mode).Punches("08:00", checkOut.ToString(@"hh\:mm")).Run();

        r.Figures.OvertimeMinutes.ShouldBe(expected);
    }

    [Theory]
    [InlineData(RoundingMode.Up)]
    [InlineData(RoundingMode.Nearest)]
    [InlineData(RoundingMode.Down)]
    public void Zero_Unit_Ignores_Mode(RoundingMode mode)
    {
        var r = For(FX2()).Overtime("18:15", 0, mode).Punches("08:00", "20:20").Run();

        r.Figures.OvertimeMinutes.ShouldBe(125);
    }

    // 起步半小时、不取整：不足 30 分钟记 0，达到的按实际分钟
    [Theory]
    [InlineData("18:29", 0)]
    [InlineData("18:30", 30)]
    [InlineData("20:05", 125)]
    public void Minimum_Drops_Short_Overtime_And_Keeps_Actual_Minutes_Above_It(string lastPunch, int expected)
    {
        var r = For(FX2()).Overtime("18:00", 0, RoundingMode.Down, minimum: 30).Punches("08:00", lastPunch).Run();

        r.Figures.OvertimeMinutes.ShouldBe(expected);
        r.Overtime!.MinimumMinutes.ShouldBe(30);
    }

    // 向下取整到 1 小时、容忍 5 分钟：每个整点差 5 分钟以内都算满
    [Theory]
    [InlineData(54, 0)]
    [InlineData(55, 60)]
    [InlineData(60, 60)]
    [InlineData(114, 60)]
    [InlineData(115, 120)]
    [InlineData(120, 120)]
    public void Tolerance_Rounds_Up_When_Short_Of_The_Next_Step_By_At_Most_Tolerance(int raw, int expected)
    {
        var checkOut = TimeSpan.FromHours(18.25).Add(TimeSpan.FromMinutes(raw));
        var r = For(FX2()).Overtime("18:15", 60, RoundingMode.Down, tolerance: 5).Punches("08:00", checkOut.ToString(@"hh\:mm")).Run();

        r.Figures.OvertimeMinutes.ShouldBe(expected);
        r.Overtime!.RoundingToleranceMinutes.ShouldBe(5);
    }

    // 起步看取整前的实际分钟，不看容忍；容忍进位后仍按日上限封顶
    [Theory]
    [InlineData(60, null, "19:10", 0)]
    [InlineData(60, null, "19:15", 60)]
    [InlineData(null, 90, "20:10", 90)]
    public void Tolerance_Does_Not_Lift_Minimum_And_Stays_Under_Cap(int? minimum, int? cap, string lastPunch, int expected)
    {
        var r = For(FX2()).Overtime("18:15", 60, RoundingMode.Down, cap, minimum, tolerance: 5).Punches("08:00", lastPunch).Run();

        r.Figures.OvertimeMinutes.ShouldBe(expected);
    }

    [Fact]
    public void Daily_Cap_Applies_After_Nearest_Rounding()
    {
        var r = For(FX2()).Overtime("18:15", 60, RoundingMode.Nearest, 90).Punches("08:00", "20:20").Run();

        r.Figures.OvertimeMinutes.ShouldBe(90);
    }

    [Fact]
    public void Disabled_Group_Matches_Current_Result()
    {
        var current = For(FX2()).Punches("08:00", "20:40").Run();
        var disabled = For(FX2()).Overtime("18:15", 30, RoundingMode.Down);
        disabled.Group.SetOvertimeEnabled(false);
        var r = disabled.Punches("08:00", "20:40").Run();

        r.Figures.OvertimeMinutes.ShouldBe(0);
        r.Figures.ShouldBe(current.Figures);
    }

    [Fact]
    public void Later_Makeup_Extends_Overtime_When_Enabled()
    {
        var r = For(FX2()).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", "17:32", "20:30").Makeup("20:30").Run();

        r.Figures.OvertimeMinutes.ShouldBe(120);
        r.Figures.TotalWorkMinutes.ShouldBe(570);
        r.Segments[^1].CheckOutUtc.ShouldBe(Utc("17:32"));
        r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.OvertimeMakeup);
    }

    [Theory]
    [InlineData(DayKind.RestDay, "20:40", 600)]          // 段内 480 + 18:15–20:40 的 145 = 625，取整 600
    [InlineData(DayKind.RestDay, "17:30", 480)]
    [InlineData(DayKind.PublicHoliday, "20:40", 600)]
    public void Rest_Day_Uses_Template_Shift(DayKind kind, string checkout, int overtime)
    {
        var r = For(FX4()).AsKind(kind).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", checkout).Run();

        r.Figures.OvertimeMinutes.ShouldBe(overtime);
        r.Figures.TotalWorkMinutes.ShouldBe(0);
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }

    [Fact]
    public void Rest_Day_Makeup_Counts()
    {
        var r = For(FX4()).AsKind(DayKind.RestDay).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", "17:30").Makeup("17:30").Run();

        r.Figures.OvertimeMinutes.ShouldBe(480);
        r.Warnings.ShouldNotContain(w => w.Code == WarningCodes.OvertimeMakeup);
    }

    [Fact]
    public void Rest_Day_With_One_Pair_And_A_Leftover_Card_Counts_The_Pair_And_Flags_The_Leftover()
    {
        // 午后回来漏打上班卡：上午一对算进加班，下午只剩一张下班卡，这段在岗没算
        var r = For(FX4()).AsKind(DayKind.RestDay).Overtime("18:15", 30, RoundingMode.Down)
            .WeComPunch("08:51", Request.PunchType.CheckIn, default).WeComPunch("12:41", Request.PunchType.CheckOut, default).WeComPunch("17:32", Request.PunchType.CheckIn, default).Run();

        r.Figures.OvertimeMinutes.ShouldBeGreaterThan(0);
        r.Figures.OvertimeMinutes.ShouldBeLessThan(240);
        r.Overtime!.UnpairedPunches.ShouldBe(1);
        r.Warnings.ShouldContain(w => w.Code == WarningCodes.OvertimePartlyUnpaired);

        var paired = For(FX4()).AsKind(DayKind.RestDay).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", "17:30").Run();
        paired.Overtime!.UnpairedPunches.ShouldBe(0);
        paired.Warnings.ShouldNotContain(w => w.Code == WarningCodes.OvertimePartlyUnpaired);
    }

    [Fact]
    public void Rest_Day_Unpaired_Or_Out_Of_Template_Yields_Zero()
    {
        var single = For(FX4()).AsKind(DayKind.RestDay).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00").Run();
        single.Figures.OvertimeMinutes.ShouldBe(0);
        single.Warnings.ShouldContain(w => w.Code == WarningCodes.OvertimeUnpaired);
        single.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);

        var early = For(FX4()).AsKind(DayKind.RestDay).Overtime("18:15", 30, RoundingMode.Down).Punches("05:00", "06:30").Run();
        early.Figures.OvertimeMinutes.ShouldBe(0);
        early.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }

    [Fact]
    public void Missing_Start_Time_Yields_Zero_With_Warning()
    {
        var workday = For(FX2()).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", "20:40");
        workday.Shift.SetOvertimeStartTime(null);
        var w = workday.Run();
        w.Figures.OvertimeMinutes.ShouldBe(0);
        w.Warnings.ShouldContain(x => x.Code == WarningCodes.OvertimeStartMissing);

        var rest = For(FX4()).AsKind(DayKind.RestDay).Overtime("18:15", 30, RoundingMode.Down).NoOvertimeTemplate().Punches("08:00", "20:40").Run();
        rest.Figures.OvertimeMinutes.ShouldBe(0);
        rest.Warnings.ShouldContain(x => x.Code == WarningCodes.OvertimeTemplateMissing);
    }

    [Fact]
    public void Overtime_Is_Zero_When_Shift_Mismatches()
    {
        var input = For(FX2()).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", "20:40").Build();
        AttendanceCalculator.Calculate(input).Figures.OvertimeMinutes.ShouldBe(120);

        // 排白班连着上夜班：08:07 的下班卡被挑作上班卡、配上了对，判班次不符；HR 确认排班无误后才按卡算加班
        CalculationScenario NightOnDayShift() => For(FX2().SetPunchWindow(TimeSpan.FromHours(4), TimeSpan.FromHours(28))).Overtime("18:15", 30, RoundingMode.Down)
            .WeComPunch("-1.19:40", PunchType.CheckIn, WeComPunchMark.None).WeComPunch("08:07", PunchType.CheckOut, WeComPunchMark.None)
            .WeComPunch("19:49", PunchType.CheckIn, WeComPunchMark.None).WeComPunch("1.02:06", PunchType.CheckOut, WeComPunchMark.None);
        var mismatch = NightOnDayShift().Run();
        mismatch.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.ShiftMismatch);
        mismatch.Figures.OvertimeMinutes.ShouldBe(0);
        NightOnDayShift().ScheduleConfirmed().Run().Figures.OvertimeMinutes.ShouldBeGreaterThan(0);

        var excused = For(FX2()).Overtime("18:15", 30, RoundingMode.Down).Punches("08:20", "20:40").Excuse(AttendanceIssueFlags.Late).Run();
        excused.Figures.LateMinutes.ShouldBe(0);
        excused.Figures.OvertimeMinutes.ShouldBe(120);

        For(FX2()).Overtime("18:15", 30, RoundingMode.Down).PresumedPresent().Punches("08:00", "20:40").Run().Figures.OvertimeMinutes.ShouldBe(0);
    }

    // 逐日页据此解释加班：计入的时段、取整前分钟与套用的规则，和取整后的加班对得上
    [Fact]
    public void Detail_Explains_How_The_Overtime_Was_Rounded()
    {
        var workday = For(FX2()).Overtime("18:15", 30, RoundingMode.Down, 150).Punches("08:00", "20:40").Run();
        workday.Figures.OvertimeMinutes.ShouldBe(120);
        workday.Overtime!.Spans.ShouldBe(new[] { new UtcInterval(Utc("18:15"), Utc("20:40")) });
        workday.Overtime.MeasuredMinutes.ShouldBe(145);
        (workday.Overtime.RoundingMinutes, workday.Overtime.RoundingMode, workday.Overtime.DailyCapMinutes).ShouldBe((30, RoundingMode.Down, (int?)150));
        workday.Overtime.StartTime.ShouldBe(new TimeSpan(18, 15, 0));

        // 休息日段内在岗与起算以后的在岗都算，时段合计就是取整前的分钟
        var rest = For(FX4()).AsKind(DayKind.RestDay).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", "20:40").Run();
        rest.Overtime!.MeasuredMinutes.ShouldBe(625);
        rest.Overtime.Spans.Sum(x => x.Minutes).ShouldBe(625);
        rest.Overtime.StartTime.ShouldBe(new TimeSpan(18, 15, 0));

        For(FX2()).Punches("08:00", "20:40").Run().Overtime.ShouldBeNull();
    }

    [Fact]
    public void Clerk_Overtime_Drops_The_System_Detail()
    {
        var scenario = For(FX2()).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", "20:40");
        var clerk = new ClerkDayOverride(8m, ClerkMarks.None, 3m, Guid.NewGuid());

        AttendanceCalculator.Calculate(scenario.Build() with { ClerkOverride = clerk }).Overtime.ShouldBeNull();
    }

    // 以文员为准：统计加班的天加班取文员加班行（空记 0）；组之后关了统计加班，存下的加班行不再计；
    // 工作日正班行空、只记了加班行的，加班行当正班
    [Theory]
    [InlineData(true, 8.0, 3.0, 480, 180)]
    [InlineData(true, 8.0, 0.0, 480, 0)]
    [InlineData(false, 8.0, 3.0, 480, 0)]
    [InlineData(true, null, 7.5, 450, 0)]
    [InlineData(false, null, 7.5, 450, 0)]
    public void Clerk_Choice_Takes_The_Overtime_Row_Only_Where_The_Group_Counts_Overtime(bool counted, double? clerkHours, double clerkOvertime, int expectedWork, int expectedOvertime)
    {
        var scenario = For(FX2()).Overtime("18:15", 30, RoundingMode.Down).Punches("08:00", "20:40");
        if (!counted) scenario.Group.SetOvertimeEnabled(false);
        var clerk = new ClerkDayOverride((decimal?)clerkHours, ClerkMarks.None, (decimal)clerkOvertime, Guid.NewGuid());

        var figures = AttendanceCalculator.Calculate(scenario.Build() with { ClerkOverride = clerk }).Figures;
        figures.TotalWorkMinutes.ShouldBe(expectedWork);
        figures.OvertimeMinutes.ShouldBe(expectedOvertime);
    }

    // 班次不符被 HR 免责（或入职日豁免）后，按卡算的加班照计；没免责的待核对日仍为 0
    [Theory]
    [InlineData("unexcused", false)]
    [InlineData("excused", true)]
    [InlineData("hire-day", true)]
    public void Shift_Mismatch_Blocks_Overtime_Only_When_Not_Excused(string mode, bool counted)
    {
        CalculationScenario NightOnDayShift()
        {
            var s = For(FX2().SetPunchWindow(TimeSpan.FromHours(4), TimeSpan.FromHours(28))).Overtime("18:15", 30, RoundingMode.Down)
                .WeComPunch("-1.19:40", PunchType.CheckIn, WeComPunchMark.None).WeComPunch("08:07", PunchType.CheckOut, WeComPunchMark.None)
                .WeComPunch("19:49", PunchType.CheckIn, WeComPunchMark.None).WeComPunch("1.02:06", PunchType.CheckOut, WeComPunchMark.None);
            return mode switch
            {
                "excused" => s.Excuse(AttendanceIssueFlags.ShiftMismatch),
                "hire-day" => s.HireDay(),
                _ => s
            };
        }

        var r = NightOnDayShift().Run();
        (r.Figures.OvertimeMinutes > 0).ShouldBe(counted, mode);
    }

    // 正班分钟 = 应出勤扣掉班内加班起算之后那段；没开统计加班、或起算时刻在班外时等于应出勤
    [Theory]
    [InlineData("NIGHT", "1.06:00", true, 600, 480)]
    [InlineData("NIGHT", "1.06:00", false, 600, 600)]
    [InlineData("FX2", "18:15", true, 570, 570)]
    [InlineData("FX2", "17:00", true, 570, 540)]
    public void The_regular_minutes_leave_out_the_in_shift_part_after_the_overtime_start(string shift, string start, bool counted, int scheduled, int expected)
    {
        var scenario = For(shift == "NIGHT" ? NIGHT() : FX2()).Overtime(start, 30, RoundingMode.Down);
        var input = scenario.Build();
        ClerkDayOverride.RegularMinutes(input.Shift, input.Schedule, counted, Tz, scheduled).ShouldBe(expected);
    }

    // 夜班只记加班行 10 小时：正班 8、加班 2，与比对用的拆分点一致
    [Fact]
    public void An_overtime_row_only_night_shift_day_splits_at_the_regular_minutes()
    {
        var scenario = For(NIGHT()).Overtime("1.06:00", 0, RoundingMode.Down).NightShiftPunches();
        var figures = AttendanceCalculator.Calculate(scenario.Build() with { ClerkOverride = new ClerkDayOverride(null, ClerkMarks.None, 10m, Guid.NewGuid()) }).Figures;
        (figures.TotalWorkMinutes, figures.OvertimeMinutes).ShouldBe((480, 120));
    }

    // 夜班应出勤 10 小时、正班 8 小时：带符号的剩下时长按正班算，与比对同一个口径
    [Theory]
    [InlineData(ClerkMarks.PersonalLeave, false, 240, 0)]
    [InlineData(ClerkMarks.Absent, false, 0, 240)]
    [InlineData(ClerkMarks.PersonalLeave, true, 240, 0)]
    public void A_marked_night_shift_day_leaves_the_regular_minutes_minus_the_clerk_hours(ClerkMarks marks, bool keepSystemType, int expectedLeave, int expectedAbsent)
    {
        var scenario = For(NIGHT()).Overtime("1.06:00", 0, RoundingMode.Down);
        if (keepSystemType) scenario = scenario.Leave("20:00", "1.08:00", LeaveType.Sick, 10);
        var figures = AttendanceCalculator.Calculate(scenario.Build() with { ClerkOverride = new ClerkDayOverride(4m, marks, 0m, Guid.NewGuid(), KeepSystemLeaveType: keepSystemType) }).Figures;
        figures.ScheduledMinutes.ShouldBe(600);
        (figures.LeaveMinutes, figures.AbsentMinutes).ShouldBe((expectedLeave, expectedAbsent));
    }
}
