using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public class AttendanceCalculator_Excusal_Tests
{
    [Fact]
    public void Credited_Work_Never_Goes_Past_The_Schedule_Less_Leave()
    {
        var result = For(FX2()).LeaveHalfDay(Day, Request.DayPart.Morning, Day, Request.DayPart.Morning).Excuse(AttendanceIssueFlags.Absent).Run();

        result.Figures.LeaveMinutes.ShouldBeGreaterThan(0);
        result.Figures.TotalWorkMinutes.ShouldBe(result.Figures.ScheduledMinutes - result.Figures.LeaveMinutes);
    }

    [Fact]
    public void Outing_Time_Already_In_Work_Is_Not_Taken_Off_The_Credit()
    {
        var plain = For(FX2()).Outing("08:00", "12:00").Run();
        var result = For(FX2()).Outing("08:00", "12:00").Excuse(AttendanceIssueFlags.Absent).Run();

        plain.Figures.OutingMinutes.ShouldBeGreaterThan(0);
        plain.Figures.TotalWorkMinutes.ShouldBe(plain.Figures.OutingMinutes);
        result.Figures.TotalWorkMinutes.ShouldBe(result.Figures.ScheduledMinutes);
    }

    [Fact]
    public void Unexcused_Penalties_Still_Hold_Work_Below_The_Schedule()
    {
        var result = For(FX2()).Punches("08:20", "17:00").Excuse(AttendanceIssueFlags.Late).Run();

        result.Figures.LateMinutes.ShouldBe(0);
        result.Figures.EarlyLeaveMinutes.ShouldBe(30);
        result.Figures.TotalWorkMinutes.ShouldBe(result.Figures.ScheduledMinutes - 30);
    }

    [Fact]
    public void Excusing_Only_A_Missing_Card_Leaves_Work_As_Punched()
    {
        var plain = For(FX2()).Punches("08:00").Run();
        var excused = For(FX2()).Punches("08:00").Excuse(AttendanceIssueFlags.MissingCheckOut).Run();

        plain.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.MissingCheckOut);
        excused.Figures.TotalWorkMinutes.ShouldBe(plain.Figures.TotalWorkMinutes);
    }
}
