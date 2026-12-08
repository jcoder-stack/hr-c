using System;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public class AttendanceCalculator_PresumedPresent_Tests
{
    [Fact]
    public void A_Workday_Is_Full_Attendance_Whatever_The_Punches()
    {
        var r = For(FX4()).PresumedPresent().Run();
        r.Mode.ShouldBe(SettlementMode.PresumedPresent);
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        r.Figures.AbsentMinutes.ShouldBe(0); r.Figures.LateMinutes.ShouldBe(0); r.Figures.EarlyLeaveMinutes.ShouldBe(0);
        r.Figures.TotalWorkMinutes.ShouldBe(480); r.Figures.ScheduledMinutes.ShouldBe(480);
        r.Segments.ShouldBeEmpty();

        var withLeave = For(FX4()).PresumedPresent().LeaveHalfDay(DayPart.Morning).Run();
        var withLeaveAndPunches = For(FX4()).PresumedPresent().LeaveHalfDay(DayPart.Morning).Punches("09:40", "12:30", "15:00").Run();
        withLeaveAndPunches.Figures.ShouldBe(withLeave.Figures with { PunchCount = 3 });
        withLeaveAndPunches.Warnings.ShouldNotContain(w => w.Code == WarningCodes.UnusedPunches);
    }

    [Fact]
    public void Leave_Outing_And_Trip_Minutes_Follow_The_Request_Policies()
    {
        var leave = For(FX4()).PresumedPresent().LeaveHalfDay(DayPart.Morning).Run();
        leave.Figures.LeaveMinutes.ShouldBe(For(FX4()).LeaveHalfDay(DayPart.Morning).Punches("13:20", "17:30").Run().Figures.LeaveMinutes);
        leave.AppliedRequests.Single().LeaveType.ShouldBe(LeaveType.Personal);

        For(FX4()).PresumedPresent().Outing("14:00", "16:00").Run().Figures.OutingMinutes.ShouldBe(120);
        For(FX4()).PresumedPresent().TripWholeDay().Run().Figures.BusinessTripMinutes.ShouldBe(480);
    }

    [Fact]
    public void Workday_Without_Shift_Still_Warns()
    {
        var r = For(FX4()).PresumedPresent().NoShift().Run();
        r.Warnings.ShouldContain(w => w.Code == WarningCodes.NoShift);
        r.Mode.ShouldBe(SettlementMode.PresumedPresent);
    }

    [Fact]
    public void Rest_Day_Calendar_Leave_Is_Recorded()
    {
        var r = For(FX4()).PresumedPresent().AsKind(DayKind.RestDay)
            .Rule(LeaveType.Personal, new LeaveRule(FixturePolicy, LeaveDurationBasis.CalendarDays))
            .LeaveHalfDay(Day, DayPart.Morning, Day, DayPart.Afternoon).Run();
        r.Figures.LeaveMinutes.ShouldBe(480);
        r.Mode.ShouldBe(SettlementMode.PresumedPresent);
    }

    [Fact]
    public void Excusal_Has_Nothing_To_Clear()
    {
        var r = For(FX4()).PresumedPresent().Excuse(AttendanceIssueFlags.Absent | AttendanceIssueFlags.Late).Run();
        r.RawFigures.ShouldBeNull();
        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
    }
}
