using System;
using System.Linq;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

public class AttendanceCalculator_Correction_Tests
{
    [Fact]
    public void Voided_Punch_Is_Dropped_Before_Matching_And_Warned()
    {
        var voided = Guid.NewGuid();
        var r = For(FX2()).Punch("08:00", voided).Punch("17:30").VoidedPunches(voided).Run();

        r.Figures.PunchCount.ShouldBe(1);
        r.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.MissingCheckIn);
        r.Warnings.Select(w => w.Code).ShouldContain(WarningCodes.PunchVoided);
    }

    [Fact]
    public void Excusing_Late_Clears_Only_Late_And_Keeps_The_Raw_Figures()
    {
        var raw = For(FX2()).Punches("08:20", "17:30").Run();
        raw.Figures.LateMinutes.ShouldBe(20);

        var r = For(FX2()).Punches("08:20", "17:30").Excuse(AttendanceIssueFlags.Late).Run();

        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        r.Figures.LateMinutes.ShouldBe(0);
        r.Figures.TotalWorkMinutes.ShouldBe(raw.Figures.TotalWorkMinutes + 20);
        r.RawFigures.ShouldBe(raw.Figures);

        var seg = r.Segments[0];
        seg.LateMinutes.ShouldBe(0);
        seg.Flags.ShouldNotHaveFlag(AttendanceIssueFlags.Late);
        seg.ArrivalDelayMinutes.ShouldBe(20);

        // 只豁免迟到：同一天的缺卡照样留着
        var missing = For(FX2()).Punch("08:20").Excuse(AttendanceIssueFlags.Late).Run();
        missing.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.MissingCheckOut);
        missing.RawFigures!.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.Late);
    }

    [Fact]
    public void Excusing_Absence_Zeroes_The_Minutes_And_Credits_The_Scheduled_Work()
    {
        var raw = For(FX2()).Run();
        raw.Figures.AbsentMinutes.ShouldBeGreaterThan(0);

        var r = For(FX2()).Excuse(AttendanceIssueFlags.Absent | AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut).Run();

        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        r.Figures.AbsentMinutes.ShouldBe(0);
        r.Figures.TotalWorkMinutes.ShouldBe(r.Figures.ScheduledMinutes);
        r.RawFigures!.TotalWorkMinutes.ShouldBe(raw.Figures.TotalWorkMinutes);
    }

    [Theory]
    [InlineData("08:00", AttendanceIssueFlags.MissingCheckOut)]
    [InlineData("17:30", AttendanceIssueFlags.MissingCheckIn)]
    public void Excusing_Absence_Also_Excuses_Missing_Punches(string punch, AttendanceIssueFlags missing)
    {
        var r = For(FX2()).Punch(punch).Excuse(AttendanceIssueFlags.Absent).Run();

        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.None);
        r.Segments[0].Flags.ShouldBe(AttendanceIssueFlags.None);
        r.RawFigures!.IssueFlags.ShouldHaveFlag(missing);
    }

    [Fact]
    public void Excusing_Absence_Keeps_Late_And_Early_Leave()
    {
        var r = For(FX2()).Punches("08:20", "17:00").Excuse(AttendanceIssueFlags.Absent).Run();

        r.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Late | AttendanceIssueFlags.EarlyLeave);
        r.Figures.LateMinutes.ShouldBe(20);
        r.Figures.EarlyLeaveMinutes.ShouldBe(30);
    }

    [Fact]
    public void Excusing_Missing_Punches_Does_Not_Excuse_Absence()
    {
        var r = For(FX2()).Excuse(AttendanceIssueFlags.MissingCheckIn | AttendanceIssueFlags.MissingCheckOut).Run();

        r.Figures.IssueFlags.ShouldHaveFlag(AttendanceIssueFlags.Absent);
        r.Figures.AbsentMinutes.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void A_Normal_Day_Keeps_No_Raw_Figures()
        => For(FX2()).Punches("08:00", "17:30").Excuse(AttendanceIssueFlags.Late).Run().RawFigures.ShouldBeNull();
}
