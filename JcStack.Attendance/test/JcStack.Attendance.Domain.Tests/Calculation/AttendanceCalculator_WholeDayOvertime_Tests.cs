using JcStack.Attendance.Policy;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>按计薪方式配了「周六出勤工时记加班」的人，周六这个排班工作日的在岗工时整天记加班、正班为 0；出勤与判罚照常按班次判。</summary>
public class AttendanceCalculator_WholeDayOvertime_Tests
{
    [Theory]
    // 班内 480 + 18:00 起算后的 160，按半小时向下取整
    [InlineData("20:40", 630)]
    // 只上到下班：班内 480 全部记加班
    [InlineData("17:30", 480)]
    public void Whole_day_work_counts_as_overtime_and_leaves_no_regular_hours(string checkOut, int overtime)
    {
        var r = For(FX4()).Overtime("18:00", 30, RoundingMode.Down).WholeDayOvertime().Punches("08:00", "11:50", "13:20", checkOut).Run();

        r.Figures.OvertimeMinutes.ShouldBe(overtime);
        r.Figures.TotalWorkMinutes.ShouldBe(0);
        r.Figures.AbsentMinutes.ShouldBe(0);
        r.Overtime!.WholeDay.ShouldBeTrue();
    }

    [Fact]
    public void Lateness_is_still_judged_against_the_shift()
    {
        var r = For(FX2()).Overtime("18:00", 30, RoundingMode.Down).WholeDayOvertime().Punches("08:20", "17:30").Run();

        r.Figures.LateMinutes.ShouldBe(20);
        r.Figures.TotalWorkMinutes.ShouldBe(0);
        r.Figures.OvertimeMinutes.ShouldBe(540);
    }

    [Fact]
    public void Group_without_overtime_statistics_keeps_regular_hours()
    {
        var r = For(FX2()).WholeDayOvertime().Punches("08:00", "17:30").Run();

        r.Figures.TotalWorkMinutes.ShouldBe(570);
        r.Figures.OvertimeMinutes.ShouldBe(0);
    }
}
