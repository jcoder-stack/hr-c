using System;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement.FrontlineReconcile;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Settlement;

public class FrontlineClerkChoice_Tests
{
    private static readonly Guid Template = Guid.NewGuid();

    private static FrontlineOurDay Rest(Guid? template = null, bool hrOverride = false, bool clerkWorkday = false)
        => new(DayKind.RestDay, 0m, Array.Empty<LeaveType>(), 0, false, WorkdayShiftId: template, HrOverride: hrOverride, ClerkWorkday: clerkWorkday);

    private static FrontlineOurDay Workday(decimal hours = 8m, bool counted = false, int scheduled = 480)
        => new(DayKind.ScheduledWorkday, hours, Array.Empty<LeaveType>(), 0, false, 0m, counted, scheduled);

    // 休息日文员记了正班小时：一并排上本组平时的班；取不到班次、HR 已在这天单独排过班的不提供
    [Theory]
    [InlineData("8", true, false, ClerkChoiceUnavailable.None, true)]
    [InlineData("4⊙", true, false, ClerkChoiceUnavailable.None, true)]
    [InlineData("8", false, false, ClerkChoiceUnavailable.NoWorkdayShift, false)]
    [InlineData("8", true, true, ClerkChoiceUnavailable.ScheduleOverridden, false)]
    // 休息日只写了旷工、事假、调休，没有正班小时：没有意义，不提供
    [InlineData("○", true, false, ClerkChoiceUnavailable.MarksOnOffDay, false)]
    [InlineData("⊙", true, false, ClerkChoiceUnavailable.MarksOnOffDay, false)]
    [InlineData("◆", true, false, ClerkChoiceUnavailable.MarksOnOffDay, false)]
    // 司龄假、公假、法定节假日、正常、空格本来就不能套用
    [InlineData("◎", true, false, ClerkChoiceUnavailable.Cell, false)]
    public void A_rest_day_with_clerk_hours_is_offered_only_with_a_workday_to_schedule(string text, bool hasTemplate, bool hrOverride, ClerkChoiceUnavailable expected, bool addsWorkday)
    {
        var choice = FrontlineComparer.ClerkChoice(FrontlineCell.Parse(text), 0m, Rest(hasTemplate ? Template : null, hrOverride));

        choice.Unavailable.ShouldBe(expected);
        (choice.Effect != null).ShouldBe(expected == ClerkChoiceUnavailable.None);
        choice.WorkdayShiftId.ShouldBe(addsWorkday ? Template : null);
    }

    [Fact]
    public void A_day_without_a_schedule_row_is_not_offered()
        => FrontlineComparer.ClerkChoice(FrontlineCell.Parse("8"), 0m, FrontlineOurDay.None).Unavailable.ShouldBe(ClerkChoiceUnavailable.NoSchedule);

    [Fact]
    public void A_workday_needs_no_extra_schedule()
    {
        var choice = FrontlineComparer.ClerkChoice(FrontlineCell.Parse("8"), 0m, Workday() with { WorkdayShiftId = Template });
        choice.Unavailable.ShouldBe(ClerkChoiceUnavailable.None);
        choice.WorkdayShiftId.ShouldBeNull();
    }

    // 这天是上一次以文员为准排上的班：再选时仍按系统原本的休息日判断
    [Theory]
    [InlineData("8", ClerkChoiceUnavailable.None)]
    [InlineData("○", ClerkChoiceUnavailable.MarksOnOffDay)]
    public void A_workday_scheduled_by_an_earlier_clerk_choice_is_still_judged_as_the_rest_day_it_was(string text, ClerkChoiceUnavailable expected)
    {
        var day = Workday() with { WorkdayShiftId = Template, ClerkWorkday = true };
        var choice = FrontlineComparer.ClerkChoice(FrontlineCell.Parse(text), 0m, day);
        choice.Unavailable.ShouldBe(expected);
        if (expected == ClerkChoiceUnavailable.None) choice.WorkdayShiftId.ShouldBe(Template);
    }

    // 休息日只记加班行（开了统计加班）：没有正班，不排班，照记加班
    [Fact]
    public void A_rest_day_with_only_overtime_keeps_the_rest_day()
    {
        var choice = FrontlineComparer.ClerkChoice(FrontlineCell.Parse(""), 8m, Rest(Template) with { OvertimeCounted = true });
        choice.Unavailable.ShouldBe(ClerkChoiceUnavailable.None);
        choice.WorkdayShiftId.ShouldBeNull();
        choice.Effect!.Overtime.ShouldBe(8m);
    }

    // 没开统计加班的组休息日只记加班行：没有可记的数，原因单独标出
    [Fact]
    public void A_rest_day_with_only_overtime_on_a_group_not_counting_overtime_says_so()
        => FrontlineComparer.ClerkChoice(FrontlineCell.Parse(""), 8m, Rest(Template)).Unavailable.ShouldBe(ClerkChoiceUnavailable.OvertimeNotCounted);

    // 小时已满应出勤还带事假：没有剩下的时长，不记 0 分钟的假
    [Fact]
    public void Full_hours_with_a_leave_mark_record_no_leave()
    {
        var result = AttendanceCalculator.Calculate(For(FX4()).Punches("08:00", "11:50", "13:20", "17:30").Build() with { ClerkOverride = new ClerkDayOverride(10m, ClerkMarks.PersonalLeave, 0m, Guid.NewGuid()) });
        result.Figures.TotalWorkMinutes.ShouldBe(600);
        result.Figures.LeaveMinutes.ShouldBe(0);
        result.AppliedRequests.ShouldNotContain(a => a.Kind == AppliedRequestKind.Leave);
    }

    // 正班 + 加班行正好等于系统正班：比对不算差异，以文员为准时也整体当正班，两边同一个读法
    [Theory]
    [InlineData(true, 8.0, 0.0)]
    [InlineData(false, 8.0, null)]
    public void The_sum_rule_reads_the_same_when_comparing_and_when_taking_the_clerk(bool counted, double expectedHours, double? expectedOvertime)
    {
        var day = Workday(8m, counted) with { AbsentMinutes = 30 };
        var cell = FrontlineCell.Parse("4");

        FrontlineComparer.Issues(cell, day, 4m).ShouldBe(FrontlineDayIssue.Absent);
        var effect = FrontlineComparer.ClerkChoice(cell, 4m, day).Effect!;
        effect.Hours.ShouldBe((decimal)expectedHours);
        effect.Overtime.ShouldBe(expectedOvertime.HasValue ? (decimal)expectedOvertime.Value : null);

        var scenario = For(FX4()).Overtime("18:00", 1, RoundingMode.Down).Punches("08:00", "11:50", "13:20", "17:30");
        if (!counted) scenario.Group.SetOvertimeEnabled(false);
        var figures = AttendanceCalculator.Calculate(scenario.Build() with { ClerkOverride = new ClerkDayOverride(4m, ClerkMarks.None, 4m, Guid.NewGuid()) }).Figures;
        figures.TotalWorkMinutes.ShouldBe(480);
        figures.OvertimeMinutes.ShouldBe(0);
    }

    // 工作日不满一天的小时带符号：小时记工时，剩下的按符号记事假、调休或旷工
    [Theory]
    [InlineData(ClerkMarks.PersonalLeave, LeaveType.Personal, false)]
    [InlineData(ClerkMarks.CompensatoryLeave, LeaveType.CompensatoryTime, false)]
    [InlineData(ClerkMarks.Absent, null, true)]
    public void Partial_hours_with_a_mark_split_the_day(ClerkMarks marks, LeaveType? leave, bool absent)
    {
        var correctionId = Guid.NewGuid();
        var result = AttendanceCalculator.Calculate(For(FX4()).Punches("08:00", "11:50").Build() with { ClerkOverride = new ClerkDayOverride(4m, marks, 0m, correctionId) });
        var f = result.Figures;
        f.ScheduledMinutes.ShouldBe(480);

        f.TotalWorkMinutes.ShouldBe(240);
        f.LeaveMinutes.ShouldBe(leave == null ? 0 : 240);
        f.AbsentMinutes.ShouldBe(absent ? 240 : 0);
        f.IssueFlags.ShouldBe(absent ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None);
        result.AppliedRequests.Where(a => a.Kind == AppliedRequestKind.Leave).Select(a => (a.LeaveType, a.EffectiveMinutes))
            .ShouldBe(leave == null ? Array.Empty<(LeaveType?, int)>() : new (LeaveType?, int)[] { (leave, 240) });
    }

    // 只写小时：系统的请假与旷工照留，但与文员工时合计不超过应出勤
    [Theory]
    [InlineData(8.0, 0)]
    [InlineData(6.0, 120)]
    [InlineData(4.0, 240)]
    public void Hours_only_caps_the_system_leave_at_what_the_hours_leave_over(double hours, int expectedLeave)
    {
        var result = AttendanceCalculator.Calculate(For(FX4()).Leave("08:00", "11:50", statedHours: 4).Punches("13:20", "17:30").Build()
            with { ClerkOverride = new ClerkDayOverride((decimal)hours, ClerkMarks.None, 0m, Guid.NewGuid()) });

        result.RawFigures!.LeaveMinutes.ShouldBe(240);
        result.Figures.TotalWorkMinutes.ShouldBe((int)(hours * 60));
        result.Figures.LeaveMinutes.ShouldBe(expectedLeave);
        result.AppliedRequests.Where(a => a.Kind == AppliedRequestKind.Leave).Sum(a => a.EffectiveMinutes).ShouldBe(expectedLeave);
    }

    [Theory]
    [InlineData(8.0, 0)]
    [InlineData(4.0, 240)]
    public void Hours_only_keeps_the_system_absence_within_the_day(double hours, int expectedAbsent)
    {
        var result = AttendanceCalculator.Calculate(For(FX4()).Build() with { ClerkOverride = new ClerkDayOverride((decimal)hours, ClerkMarks.None, 0m, Guid.NewGuid()) });

        result.RawFigures!.AbsentMinutes.ShouldBe(480);
        result.Figures.AbsentMinutes.ShouldBe(expectedAbsent);
        result.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.Absent).ShouldBe(expectedAbsent > 0);
        result.Figures.IssueFlags.HasFlag(AttendanceIssueFlags.MissingCheckIn).ShouldBeFalse();
    }

    // 忽略加班：正班照采用、加班保持系统；休息日只有加班行的没有可采用的正班
    [Theory]
    [InlineData("8", 2.0, true, true, null)]
    [InlineData("8", 2.0, true, false, 2.0)]
    public void Ignoring_overtime_adopts_only_the_regular_row(string text, double overtime, bool counted, bool ignore, double? expectedOvertime)
    {
        var effect = FrontlineComparer.ClerkChoice(FrontlineCell.Parse(text), (decimal)overtime, Workday(counted: counted), adoptOvertime: !ignore).Effect!;
        effect.Hours.ShouldBe(8m);
        effect.Overtime.ShouldBe(expectedOvertime.HasValue ? (decimal)expectedOvertime.Value : null);
    }

    [Fact]
    public void Ignoring_overtime_on_a_rest_day_with_only_an_overtime_row_offers_nothing()
        => FrontlineComparer.ClerkChoice(FrontlineCell.Parse(""), 8m, Rest(Template) with { OvertimeCounted = true }, adoptOvertime: false)
            .Unavailable.ShouldBe(ClerkChoiceUnavailable.OvertimeIgnored);

    // 忽略假别以文员为准：系统当天有请假的，假别照系统，按原比例调成文员的时长（取整到分钟，合计正好等于文员时长）；没有请假时才用文员写的假别
    [Theory]
    [InlineData(4.0, false)]
    [InlineData(4.0, true)]
    [InlineData(5.0, true)]
    [InlineData(7.9, true)]
    public void Keeping_the_system_leave_type_scales_the_system_leave_to_the_clerk_duration(double clerkHours, bool twoRequests)
    {
        var scenario = twoRequests ? For(FX4()).Leave("08:00", "11:50", LeaveType.Sick, 4).Leave("13:20", "17:30", LeaveType.Annual, 4) : For(FX4()).Leave("08:00", "17:30", LeaveType.Sick, 8);
        var input = scenario.Build();
        var system = AttendanceCalculator.Calculate(input).AppliedRequests.Where(a => a.Kind == AppliedRequestKind.Leave).ToDictionary(a => a.LeaveType!.Value, a => a.EffectiveMinutes);
        var result = AttendanceCalculator.Calculate(input with
            { ClerkOverride = new ClerkDayOverride((decimal)clerkHours, ClerkMarks.PersonalLeave, 0m, Guid.NewGuid(), KeepSystemLeaveType: true) });

        var rest = 480 - (int)Math.Round(clerkHours * 60);
        result.Figures.LeaveMinutes.ShouldBe(rest);
        var scaled = result.AppliedRequests.Where(a => a.Kind == AppliedRequestKind.Leave).ToDictionary(a => a.LeaveType!.Value, a => a.EffectiveMinutes);
        scaled.Keys.OrderBy(k => k).ShouldBe(system.Keys.OrderBy(k => k));
        scaled.Values.Sum().ShouldBe(rest);
        foreach (var (type, minutes) in scaled)
            Math.Abs(minutes - (decimal)system[type] * rest / system.Values.Sum()).ShouldBeLessThan(1m);
    }

    [Fact]
    public void Keeping_the_system_leave_type_without_system_leave_uses_the_clerk_type()
    {
        var correctionId = Guid.NewGuid();
        var result = AttendanceCalculator.Calculate(For(FX4()).Punches("08:00", "11:50").Build() with
            { ClerkOverride = new ClerkDayOverride(4m, ClerkMarks.PersonalLeave, 0m, correctionId, KeepSystemLeaveType: true) });

        result.AppliedRequests.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            a => a.LeaveType.ShouldBe(LeaveType.Personal), a => a.EffectiveMinutes.ShouldBe(240), a => a.RequestId.ShouldBe(correctionId));
    }

    // 忽略假别时司龄假 ◎ 系统没有假别：系统当天有请假才能以文员为准（假别照系统），没有请假仍不提供；不忽略时照旧不提供
    [Theory]
    [InlineData(480, true, ClerkChoiceUnavailable.None)]
    [InlineData(0, true, ClerkChoiceUnavailable.Cell)]
    [InlineData(480, false, ClerkChoiceUnavailable.Cell)]
    public void Seniority_leave_is_taken_only_with_system_leave_to_keep(int systemLeave, bool ignoreLeaveType, ClerkChoiceUnavailable expected)
        => FrontlineComparer.ClerkChoice(FrontlineCell.Parse("◎"), 0m, Workday(0m) with { LeaveMinutes = systemLeave }, keepSystemLeaveType: ignoreLeaveType).Unavailable.ShouldBe(expected);

    [Fact]
    public void Taking_seniority_leave_keeps_the_system_leave_scaled_to_the_clerk_duration()
    {
        var result = AttendanceCalculator.Calculate(For(FX4()).Leave("08:00", "17:30", LeaveType.Sick, 8).Build() with
            { ClerkOverride = new ClerkDayOverride(2m, ClerkMarks.SeniorityLeave, 0m, Guid.NewGuid(), KeepSystemLeaveType: true) });

        result.Figures.LeaveMinutes.ShouldBe(360);
        result.AppliedRequests.ShouldHaveSingleItem().ShouldSatisfyAllConditions(a => a.LeaveType.ShouldBe(LeaveType.Sick), a => a.EffectiveMinutes.ShouldBe(360));
    }
}
