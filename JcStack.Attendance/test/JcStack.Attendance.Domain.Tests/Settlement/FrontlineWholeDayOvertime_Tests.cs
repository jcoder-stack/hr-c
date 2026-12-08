using System;
using System.Collections.Generic;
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

/// <summary>周六整天记加班的天（计薪方式开了周六记加班）：文员正班行与加班行之和对系统加班，正班按 0；以及对比项只看勾上的项。</summary>
public class FrontlineWholeDayOvertime_Tests
{
    private static FrontlineOurDay WholeDaySaturday(decimal overtime, int leaveMinutes = 0)
        => new(DayKind.ScheduledWorkday, 0m, leaveMinutes > 0 ? new[] { LeaveType.Personal } : Array.Empty<LeaveType>(), 0, false, overtime, OvertimeCounted: true,
            RegularMinutes: 480, LeaveMinutes: leaveMinutes, WholeDayOvertime: true);

    // 文员写在正班行还是加班行都一样：两行之和比系统加班；对不上只报加班，不再报正班差 8
    [Theory]
    [InlineData("8", 0.0, 8.0, FrontlineDayIssue.None)]
    [InlineData("", 8.0, 8.0, FrontlineDayIssue.None)]
    [InlineData("", 10.0, 10.0, FrontlineDayIssue.None)]
    [InlineData("8", 2.0, 10.0, FrontlineDayIssue.None)]
    [InlineData("", 8.0, 7.5, FrontlineDayIssue.Overtime)]
    [InlineData("8", 0.0, 7.5, FrontlineDayIssue.Overtime)]
    // 周六请了半天假：剩下的请假时长按两行之和算
    [InlineData("4⊙", 0.0, 4.0, FrontlineDayIssue.None)]
    public void Both_rows_are_compared_with_the_system_overtime(string text, double row, double ourOvertime, FrontlineDayIssue expected)
    {
        var day = WholeDaySaturday((decimal)ourOvertime, text.Contains('⊙') ? 240 : 0);
        FrontlineComparer.Issues(FrontlineCell.Parse(text), day, (decimal)row, FrontlineCompareItems.Default).ShouldBe(expected);
    }

    [Fact]
    public void Month_totals_count_the_whole_day_as_overtime_not_regular()
    {
        var saturday = new DateOnly(2026, 10, 10);
        var clerk = new FrontlinePerson("张三", new Dictionary<DateOnly, FrontlineCell> { [saturday] = FrontlineCell.Parse("8") },
            new Dictionary<string, (string, decimal?)>(), new Dictionary<DateOnly, decimal> { [saturday] = 2m });
        var totals = FrontlineComparer.CompareTotals(clerk, new Dictionary<DateOnly, FrontlineOurDay> { [saturday] = WholeDaySaturday(10m) }, 0, 600, Array.Empty<LeaveTypeMinutes>(), FrontlineCompareItems.Default);

        totals.Single(t => t.Key == FrontlineComparer.WorkHoursKey).ShouldSatisfyAllConditions(t => t.Theirs.ShouldBe(0m), t => t.Agree.ShouldBeTrue());
        totals.Single(t => t.Key == FrontlineComparer.OvertimeKey).ShouldSatisfyAllConditions(t => t.Theirs.ShouldBe(10m), t => t.Agree.ShouldBeTrue());
    }

    // 以文员为准同一判断：工时 0，加班记两行之和；不采用加班时加班照系统，但两行之和仍算在岗
    [Theory]
    [InlineData(true, 10.0)]
    [InlineData(false, null)]
    public void Taking_the_clerk_records_both_rows_as_overtime(bool adoptOvertime, double? expectedOvertime)
    {
        var effect = FrontlineComparer.ClerkChoice(FrontlineCell.Parse("8"), 2m, WholeDaySaturday(9m), adoptOvertime).Effect!;

        effect.Hours.ShouldBe(0m);
        effect.Overtime.ShouldBe(expectedOvertime.HasValue ? (decimal)expectedOvertime.Value : null);
        effect.OnDutyOvertime.ShouldBe(10m);
    }

    [Fact]
    public void Taking_half_day_leave_on_a_whole_day_saturday_leaves_the_rest_as_leave()
    {
        var result = AttendanceCalculator.Calculate(For(FX4()).Overtime("18:00", 30, RoundingMode.Down).WholeDayOvertime().Punches("08:00", "11:50").Build() with
            { ClerkOverride = new ClerkDayOverride(4m, ClerkMarks.PersonalLeave, 0m, Guid.NewGuid()) });

        (result.Figures.TotalWorkMinutes, result.Figures.OvertimeMinutes, result.Figures.LeaveMinutes).ShouldBe((0, 240, 240));
    }

    // 默认只比工时（正班、加班）与请假时长：假别、节假日、旷工的差异不列；勾上才列
    [Theory]
    [InlineData("○", FrontlineCompareItems.Default, FrontlineDayIssue.None)]
    [InlineData("○", FrontlineCompareItems.Absent, FrontlineDayIssue.Absent)]
    [InlineData("▲", FrontlineCompareItems.Default, FrontlineDayIssue.None)]
    [InlineData("▲", FrontlineCompareItems.Holiday, FrontlineDayIssue.Holiday)]
    [InlineData("⊙", FrontlineCompareItems.Default, FrontlineDayIssue.None)]
    [InlineData("⊙", FrontlineCompareItems.LeaveType, FrontlineDayIssue.PersonalLeave)]
    public void Only_checked_items_are_reported(string text, FrontlineCompareItems items, FrontlineDayIssue expected)
    {
        var sickDay = new FrontlineOurDay(DayKind.ScheduledWorkday, 0m, new[] { LeaveType.Sick }, 0, false, RegularMinutes: 480, LeaveMinutes: 480);
        FrontlineComparer.Issues(FrontlineCell.Parse(text), sickDay, 0m, items).ShouldBe(expected);
    }
}
