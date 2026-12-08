using System;
using System.Collections.Generic;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class AttendanceDay_Tests
{
    private static readonly DateTime T0 = new(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc);

    private static DayResult Result(int late, int absent) => new(
        new DayFigures(570 - late, 60, 0, 0, late, 0, absent, 570, 2,
            (late > 0 ? AttendanceIssueFlags.Late : AttendanceIssueFlags.None) | (absent > 0 ? AttendanceIssueFlags.Absent : AttendanceIssueFlags.None)),
        new[] { new SegmentOutcome(0, T0, T0.AddHours(9.5), T0, T0.AddHours(9.5), T0.AddMinutes(late), T0.AddHours(9.5), 570 - late, late, 0, late, 0, absent, late > 0 ? AttendanceIssueFlags.Late : AttendanceIssueFlags.None) },
        new[] { new AppliedRequestOutcome(AppliedRequestKind.Leave, Guid.Empty, LeaveType.Personal, 60, 60) },
        new[] { new WarningOutcome(WarningCodes.UnusedPunches, "1") });

    [Fact]
    public void Should_Report_Changed_Only_When_Business_Fields_Differ()
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, Guid.NewGuid(), new DateOnly(2026, 1, 5));
        day.Apply(Result(5, 0), 1, DayKind.ScheduledWorkday, Guid.NewGuid(), null, null, null, T0).ShouldBeTrue();
        day.Segments.Count.ShouldBe(1); day.AppliedRequests.Count.ShouldBe(1); day.Warnings.Count.ShouldBe(1);
        day.Figures.LateMinutes.ShouldBe(5); day.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Late); day.CalculatedAtUtc.ShouldBe(T0);
        day.Figures.ScheduledMinutes.ShouldBe(570);

        var runId = Guid.NewGuid();
        day.Apply(Result(5, 0), 1, day.Kind, day.AttendanceGroupId, null, null, runId, T0.AddHours(1)).ShouldBeFalse();
        day.RecalculationRunId.ShouldBe(runId); day.CalculatedAtUtc.ShouldBe(T0.AddHours(1));

        var baseline = Result(5, 0);
        var bumped = baseline with { Figures = baseline.Figures with { LateMinutes = baseline.Figures.LateMinutes + 1 } };
        day.Apply(bumped, 1, day.Kind, day.AttendanceGroupId, null, null, null, T0).ShouldBeTrue();
        day.Figures.ShouldBe(bumped.Figures);

        day.Apply(Result(0, 60), 2, day.Kind, day.AttendanceGroupId, null, null, null, T0).ShouldBeTrue();
        day.ScheduleVersion.ShouldBe(2); day.Figures.AbsentMinutes.ShouldBe(60); day.Figures.IssueFlags.ShouldBe(AttendanceIssueFlags.Absent);
        day.Segments[0].AbsentMinutes.ShouldBe(60); day.Segments[0].LateMinutes.ShouldBe(0);
    }

    [Fact]
    public void Should_Report_Changed_When_Only_The_Makeup_Count_Differs()
    {
        var day = new AttendanceDay(Guid.NewGuid(), null, Guid.NewGuid(), new DateOnly(2026, 1, 5));
        var result = Result(5, 0);
        day.Apply(result, 1, DayKind.ScheduledWorkday, null, null, null, null, T0);

        day.Apply(result, 1, DayKind.ScheduledWorkday, null, null, null, null, T0, makeupCount: 2).ShouldBeTrue();
        day.MakeupCount.ShouldBe(2);
        day.Apply(result, 1, DayKind.ScheduledWorkday, null, null, null, null, T0, makeupCount: 2).ShouldBeFalse();
    }
}
