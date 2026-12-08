using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public class AttendanceCalculator_HireDay_Tests
{
    [Fact]
    public void Hire_Day_Without_Any_Punch_Counts_As_Present()
    {
        var input = For(FX2()).Build() with { HireDayExempt = true };
        var result = AttendanceCalculator.Calculate(input);

        result.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        result.Figures.AbsentMinutes.ShouldBe(0);
        result.HireDayExempt.ShouldBeTrue();
    }

    [Fact]
    public void Hire_Day_Counts_The_Full_Scheduled_Hours_Whether_Or_Not_The_Cards_Cover_Them()
    {
        var late = AttendanceCalculator.Calculate(For(FX2()).Punches("09:40", "18:00").Build());
        var exempt = AttendanceCalculator.Calculate(For(FX2()).Punches("09:40", "18:00").Build() with { HireDayExempt = true });
        var noCard = AttendanceCalculator.Calculate(For(FX2()).Build() with { HireDayExempt = true });

        exempt.Figures.TotalWorkMinutes.ShouldBe(exempt.Figures.ScheduledMinutes);
        exempt.Figures.LateMinutes.ShouldBe(0);
        exempt.RawFigures!.LateMinutes.ShouldBe(late.Figures.LateMinutes);
        exempt.RawFigures!.TotalWorkMinutes.ShouldBe(late.Figures.TotalWorkMinutes);
        noCard.Figures.TotalWorkMinutes.ShouldBe(noCard.Figures.ScheduledMinutes);
    }

    [Fact]
    public void Hire_Day_Still_Applies_An_Approved_Leave_And_Counts_Only_The_Rest_As_Work()
    {
        var input = For(FX2()).LeaveHalfDay(Day, Request.DayPart.Morning, Day, Request.DayPart.Morning).Build() with { HireDayExempt = true };
        var result = AttendanceCalculator.Calculate(input);

        result.Figures.LeaveMinutes.ShouldBeGreaterThan(0);
        result.Figures.TotalWorkMinutes.ShouldBe(result.Figures.ScheduledMinutes - result.Figures.LeaveMinutes);
    }

    [Fact]
    public void Hire_Day_With_An_Outing_Counts_The_Full_Scheduled_Hours()
    {
        var result = For(FX2()).Outing("08:00", "12:00").Build() with { HireDayExempt = true };

        AttendanceCalculator.Calculate(result).Figures.TotalWorkMinutes.ShouldBe(AttendanceCalculator.Calculate(result).Figures.ScheduledMinutes);
    }

    [Fact]
    public void Leave_Day_Exemption_Is_Treated_Like_The_Hire_Day_But_Marked_Apart()
    {
        var result = AttendanceCalculator.Calculate(For(FX2()).Punches("09:40").Build() with { LeaveDayExempt = true });

        result.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        result.Figures.TotalWorkMinutes.ShouldBe(result.Figures.ScheduledMinutes);
        result.LeaveDayExempt.ShouldBeTrue();
        result.HireDayExempt.ShouldBeFalse();
    }

    [Fact]
    public void Hire_Day_Off_Leaves_Judgements_Untouched()
    {
        var result = AttendanceCalculator.Calculate(For(FX2()).Build());

        result.HireDayExempt.ShouldBeFalse();
        result.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.Absent);
    }
}
