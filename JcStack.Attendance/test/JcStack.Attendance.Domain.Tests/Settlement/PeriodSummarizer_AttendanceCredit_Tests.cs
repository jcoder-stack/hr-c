using System;
using System.Linq;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement.WeComReconcile;
using Shouldly;
using Volo.Abp;
using Xunit;
using static JcStack.Attendance.Settlement.SummaryScenario;

namespace JcStack.Attendance.Settlement;

public class PeriodSummarizer_AttendanceCredit_Tests
{
    private static readonly DateOnly D1 = new(2026, 10, 1);

    [Theory]
    [InlineData(true, 25, 25, 25, 3)]
    [InlineData(false, 22, 22, 22, 0)]
    public void Public_holidays_count_as_scheduled_and_total_attendance_only_when_configured(bool configured, int scheduled, int calculated, int total, int holidayDays)
    {
        var r = new SummaryScenario().Credit(configured).PublicHolidays(3, D1).Workdays(22, D1.AddDays(3)).Run().Figures;

        r.ScheduledDays.ShouldBe(scheduled); r.CalculatedDays.ShouldBe(calculated); r.TotalAttendanceDays.ShouldBe(total); r.PublicHolidayDays.ShouldBe(holidayDays);
        r.ActualWorkDays.ShouldBe(22m, "实际出勤只算真正上班的天，法定假不含");
    }

    [Fact]
    public void Public_holidays_count_without_a_day_result_and_survive_absence_on_other_days()
    {
        var r = new SummaryScenario().Credit(true).PublicHolidays(3, D1)
            .Workday(D1.AddDays(3), Result(new Seg(0, Absent: 480))).Workday(D1.AddDays(4), null).Run().Figures;

        r.ScheduledDays.ShouldBe(5); r.CalculatedDays.ShouldBe(4); r.AbsentDays.ShouldBe(1m); r.ActualWorkDays.ShouldBe(0m); r.TotalAttendanceDays.ShouldBe(3m);
    }

    // 年假 / 事假分钟（一天 480）；算出勤的假别照记请假、不算实际出勤，只进总出勤
    [Theory]
    [InlineData(true, 480, 0, 22, 1, 1)]
    [InlineData(false, 480, 0, 21, 1, 0)]
    [InlineData(true, 240, 240, 21.5, 1, 0.5)]
    [InlineData(true, 0, 480, 21, 1, 0)]
    public void Credited_leave_types_count_in_total_attendance_not_in_actual(bool annualCredited, int annual, int personal, decimal total, decimal leaveDays, decimal credited)
    {
        var day = WithRequests(Normal(0), Leave(LeaveType.Annual, annual), Leave(LeaveType.Personal, personal));
        var scenario = new SummaryScenario().Workdays(22, D1, d => d == D1 ? day : null);
        if (annualCredited) scenario.Credit(false, LeaveType.Annual);

        var r = scenario.Run().Figures;

        r.ActualWorkDays.ShouldBe(21m); r.TotalAttendanceDays.ShouldBe(total); r.AbsenceDays.ShouldBe(22 - total); r.LeaveDays.ShouldBe(leaveDays); r.CreditedLeaveDays.ShouldBe(credited);
    }

    // 普工计时：周一至五只算司龄假，整月（周一至六）另算婚假。10-05 周一、10-10 周六各请一天婚假
    [Theory]
    [InlineData(true, 4, 6)]
    [InlineData(false, 5, 6)]
    public void Weekday_total_attendance_uses_its_own_leave_types(bool weekdaySetConfigured, decimal weekdayTotal, decimal monthTotal)
    {
        var monday = new DateOnly(2026, 10, 5);
        var marriage = WithRequests(Normal(0), Leave(LeaveType.Marriage, 480));
        var scenario = new SummaryScenario().Credit(false, LeaveType.Annual, LeaveType.Marriage)
            .Workdays(6, monday, d => d == monday || d == monday.AddDays(5) ? marriage : null);
        if (weekdaySetConfigured) scenario.WeekdayCredit(LeaveType.Annual);

        var r = scenario.Run().Figures;

        (r.WeekdayActualWorkDays, r.WeekdayTotalAttendanceDays, r.ActualWorkDays, r.TotalAttendanceDays).ShouldBe((4m, weekdayTotal, 4m, monthTotal));
    }

    [Fact]
    public void Presumed_present_days_never_deducted_leave_so_it_is_not_credited_twice()
    {
        var day = Presumed(WithRequests(Normal(0), Leave(LeaveType.Annual, 480)));

        var r = new SummaryScenario().Credit(false, LeaveType.Annual).Workdays(5, D1, d => d == D1 ? day : null).Run().Figures;

        r.ActualWorkDays.ShouldBe(5m); r.TotalAttendanceDays.ShouldBe(5m);
    }

    [Fact]
    public void WeCom_comparison_leaves_public_holidays_out_of_scheduled_days()
    {
        var figures = SummaryFigures.Empty with { ScheduledDays = 25, ActualWorkDays = 21m, PublicHolidayDays = 3, CreditedLeaveDays = 1m };
        var report = WeComMonthlyReportParser.Parse(new[]
        {
            new string?[] { "姓名", "账号", "应出勤天数", "实际出勤天数" },
            new string?[] { "某人", "a1", "22", "21" }
        });

        var cells = WeComReportComparer.Compare(report.People[0], new WeComReconcileOurSide(Policy.SettlementMode.System, figures, Array.Empty<LeaveTypeMinutes>(), 0, 0), report.Columns, report.PrecisionOf);

        cells.ShouldAllBe(c => c.Status == WeComReconcileCellStatus.Agree);
    }

    [Fact]
    public void Unknown_leave_type_in_the_setting_is_rejected()
        => Should.Throw<BusinessException>(() => AttendanceCreditRule.ParseLeaveTypes("Annual, Seniority")).Code.ShouldBe(AttendanceErrorCodes.AttendanceCreditLeaveTypeInvalid);
}

public class PeriodSummarizer_NotEmployedDays_Tests
{
    private static readonly DateOnly D1 = new(2026, 10, 12);

    // 月中入职：在职 14 个工作日全勤；入职前按本组规律是 8 个工作日、3 天法定假、2 天休息
    [Theory]
    [InlineData(true, 25, 11)]
    [InlineData(false, 22, 8)]
    public void Days_outside_employment_fill_scheduled_days_and_land_in_absence(bool holidaysCounted, int scheduled, int notEmployed)
    {
        var kinds = new[] { DayKind.PublicHoliday, DayKind.PublicHoliday, DayKind.PublicHoliday, DayKind.RestDay, DayKind.RestDay }
            .Concat(System.Linq.Enumerable.Repeat(DayKind.ScheduledWorkday, 8)).Select((k, i) => (D1.AddDays(i - 13), k)).ToArray();

        var r = new SummaryScenario().Credit(holidaysCounted).Workdays(14, D1).NotEmployed(kinds).Run().Figures;

        r.ScheduledDays.ShouldBe(scheduled); r.NotEmployedDays.ShouldBe(notEmployed);
        r.PublicHolidayDays.ShouldBe(0, "入职前的法定假不是本人的带薪假，只补进应出勤");
        r.CalculatedDays.ShouldBe(scheduled, "不在职的天没有可核算的，不能算成未核算");
        r.ActualWorkDays.ShouldBe(14m); r.TotalAttendanceDays.ShouldBe(14m); r.AbsenceDays.ShouldBe(notEmployed);
    }
}

public class PeriodSummarizer_GroupPattern_Tests
{
    private static readonly DateOnly D1 = new(2026, 10, 5);

    [Fact]
    public void Scheduled_days_follow_the_group_pattern_while_attendance_follows_the_real_schedule()
    {
        // 本组规律上 22 天；这个人把两个该上班的日子调成休息、一个该休息的日子调成上班，实际排班只有 21 个工作日
        var swappedIn = D1.AddDays(40);
        var r = new SummaryScenario().Workdays(20, D1).Workday(swappedIn, Normal())
            .RestDay(D1.AddDays(30)).RestDay(D1.AddDays(31))
            .GroupPattern(D1.AddDays(30), DayKind.ScheduledWorkday).GroupPattern(D1.AddDays(31), DayKind.ScheduledWorkday).GroupPattern(swappedIn, DayKind.RestDay)
            .Run().Figures;

        r.ScheduledDays.ShouldBe(22); r.ScheduleAdjustmentDays.ShouldBe(1); r.CalculatedDays.ShouldBe(22);
        r.ActualWorkDays.ShouldBe(21m, "调到休息日上的那天班照算出勤"); r.AbsenceDays.ShouldBe(1m, "少上的那一天落在缺勤里");
    }

    [Fact]
    public void Without_the_group_pattern_scheduled_days_are_the_real_schedule()
    {
        var r = new SummaryScenario().Workdays(21, D1).RestDay(D1.AddDays(30)).Run().Figures;

        r.ScheduledDays.ShouldBe(21); r.ScheduleAdjustmentDays.ShouldBe(0);
    }
}

public class PeriodSummarizer_PaidRestDay_Tests
{
    private static readonly DateOnly D1 = new(2026, 10, 5);

    [Fact]
    public void A_paid_rest_day_counts_as_scheduled_and_attended_but_not_as_actual_work()
    {
        var r = new SummaryScenario().Workdays(21, D1).PaidRestDay(D1.AddDays(30)).Run().Figures;

        r.PaidRestDays.ShouldBe(1); r.ScheduledDays.ShouldBe(22); r.CalculatedDays.ShouldBe(22, "调休不用核算，不能算成未核算");
        r.ActualWorkDays.ShouldBe(21m); r.TotalAttendanceDays.ShouldBe(22m); r.AbsenceDays.ShouldBe(0m);
    }

    [Fact]
    public void A_workday_swapped_for_a_paid_rest_day_leaves_no_schedule_adjustment()
    {
        // 按本组规律该上班的一天调成「调休（算出勤）」：应出勤仍是本组的 22 天，这天算出勤，不落缺勤
        var r = new SummaryScenario().Workdays(21, D1).PaidRestDay(D1.AddDays(30)).GroupPattern(D1.AddDays(30), DayKind.ScheduledWorkday).Run().Figures;

        r.ScheduledDays.ShouldBe(22); r.ScheduleAdjustmentDays.ShouldBe(0); r.AbsenceDays.ShouldBe(0m);
    }
}
