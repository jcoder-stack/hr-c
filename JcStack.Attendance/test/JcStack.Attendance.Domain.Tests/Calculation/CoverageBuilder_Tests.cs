using System;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class CoverageBuilder_Tests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly Guid Emp = Guid.NewGuid();
    private static DateTime L(DateOnly d, string hhmm) => TimeZoneInfo.ConvertTimeToUtc(d.ToDateTime(TimeOnly.Parse(hhmm), DateTimeKind.Unspecified), Tz);
    private static readonly Shift Fx4 = Shift.CreateFixed(Guid.NewGuid(), null, "FX4", "FX4", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), new TimeSpan(11, 50, 0)), new CheckInSegment(1, new TimeSpan(13, 20, 0), new TimeSpan(17, 30, 0)) }, 0, 0);

    private static DayTimeline Timeline(DateOnly d)
    {
        var (ws, we) = ScheduleGenerator.Window(d, Fx4, Tz, 4);
        var s = new EmployeeDaySchedule(Guid.NewGuid(), null, Emp, d, new ScheduleDecision(DayKind.ScheduledWorkday, Guid.NewGuid(), Fx4.Id, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, ws, we));
        // 480 是本文件夹具口径，与业务配置无关，不是 DayTimeline.Build 的默认值
        return DayTimeline.Build(s, Fx4, TimeSpan.FromHours(12), Tz, 480)!;
    }

    private static LeaveRequest Hourly(DateOnly from, string fromT, DateOnly to, string toT) => new LeaveRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null)
        .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, from, to, null, null, L(from, fromT), L(to, toT), "x", 1, DurationUnit.Hours);
    private static LeaveRequest HalfDay(DateOnly from, DayPart sp, DateOnly to, DayPart ep) => new LeaveRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null)
        .SetDetails(LeaveType.Personal, null, RequestGranularity.HalfDay, from, to, sp, ep, null, null, "x", 1, DurationUnit.Days);
    private static BusinessTripRequest Trip(DateOnly from, DayPart sp, DateOnly to, DayPart ep) => new BusinessTripRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null)
        .SetDetails(from, to, sp, ep, null, "x", 1, DurationUnit.Days);
    private static OutingRequest Outing(DateOnly d, string fromT, string toT) => new OutingRequest(Guid.NewGuid(), null, Emp, Guid.NewGuid().ToString("N"), null)
        .SetDetails(d, d, L(d, fromT), L(d, toT), null, "x", 1, DurationUnit.Hours);

    [Fact] public void Cross_Day_Hourly_Leave_Covers_Whole_Middle_Day()
    {
        var d5 = new DateOnly(2026, 1, 5);
        var cov = CoverageBuilder.Build(Timeline(d5), new[] { Hourly(new DateOnly(2026, 1, 4), "14:00", new DateOnly(2026, 1, 6), "10:00") }, Array.Empty<OutingRequest>(), Array.Empty<BusinessTripRequest>());
        cov.Leave.Intersect(Timeline(d5).SegmentSet).TotalMinutes.ShouldBe(480);
    }

    [Fact] public void Half_Day_Trip_Covers_Afternoon_Whole_Day_Morning_Across_Three_Days()
    {
        var d4 = new DateOnly(2026, 1, 4); var d5 = d4.AddDays(1); var d6 = d4.AddDays(2);
        var trip = Trip(d4, DayPart.Afternoon, d6, DayPart.Morning);
        CoverageBuilder.PartsOn(d4, d4, d6, DayPart.Afternoon, DayPart.Morning).ShouldBe((false, true));
        CoverageBuilder.PartsOn(d5, d4, d6, DayPart.Afternoon, DayPart.Morning).ShouldBe((true, true));
        CoverageBuilder.PartsOn(d6, d4, d6, DayPart.Afternoon, DayPart.Morning).ShouldBe((true, false));
        CoverageBuilder.PartsOn(d6.AddDays(1), d4, d6, DayPart.Afternoon, DayPart.Morning).ShouldBe((false, false));

        var c4 = CoverageBuilder.Build(Timeline(d4), Array.Empty<LeaveRequest>(), Array.Empty<OutingRequest>(), new[] { trip });
        c4.Trip.ShouldBe(IntervalSet.Of(Timeline(d4).Afternoon));
        CoverageBuilder.Build(Timeline(d5), Array.Empty<LeaveRequest>(), Array.Empty<OutingRequest>(), new[] { trip }).Trip.ShouldBe(IntervalSet.Of(Timeline(d5).Nominal));
        CoverageBuilder.Build(Timeline(d6), Array.Empty<LeaveRequest>(), Array.Empty<OutingRequest>(), new[] { trip }).Trip.ShouldBe(IntervalSet.Of(Timeline(d6).Morning));
    }

    [Fact] public void Half_Day_Leave_Uses_Boundary_And_Precedence_Sets_Are_Derived()
    {
        var d5 = new DateOnly(2026, 1, 5);
        var t = Timeline(d5);
        var leave = HalfDay(d5, DayPart.Morning, d5, DayPart.Morning);
        var outing = Outing(d5, "10:00", "11:00");
        var cov = CoverageBuilder.Build(t, new[] { leave }, new[] { outing }, Array.Empty<BusinessTripRequest>());
        cov.Leave.ShouldBe(IntervalSet.Of(t.Morning));
        cov.Outing.TotalMinutes.ShouldBe(60);
        cov.WorkingRequests.ShouldBe(IntervalSet.Empty);
        cov.All.Intersect(t.SegmentSet).TotalMinutes.ShouldBe(230);
        cov.ByRequest[leave.Id].ShouldBe(cov.Leave); cov.ByRequest[outing.Id].ShouldBe(cov.Outing);
    }
}
