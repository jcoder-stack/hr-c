using System;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class DayTimeline_Tests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly DateOnly Day = new(2026, 1, 5);
    private static readonly TimeSpan Split = TimeSpan.FromHours(12);
    // 480 是本文件夹具口径，与业务配置无关，不是 DayTimeline.Build 的默认值
    private static DateTime L(string hhmm, int dayOffset = 0) => TimeZoneInfo.ConvertTimeToUtc(Day.AddDays(dayOffset).ToDateTime(TimeOnly.Parse(hhmm), DateTimeKind.Unspecified), Tz);

    private static Shift Fixed(params (string s, string e)[] segs) => Shift.CreateFixed(Guid.NewGuid(), null, "S", "S",
        segs.Select((x, i) => new CheckInSegment(i, Parse(x.s), Parse(x.e))).ToList(), 0, 0);
    private static TimeSpan Parse(string t) => t.StartsWith("1.") ? TimeSpan.Parse(t[2..]) + TimeSpan.FromHours(24) : TimeSpan.Parse(t);
    private static EmployeeDaySchedule Sched(Shift? shift, DayKind kind = DayKind.ScheduledWorkday)
    {
        var (ws, we) = ScheduleGenerator.Window(Day, shift, Tz, 4);
        return new EmployeeDaySchedule(Guid.NewGuid(), null, Guid.NewGuid(), Day, new ScheduleDecision(kind, Guid.NewGuid(), shift?.Id, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, ws, we));
    }

    // 按工时对半：分界落在净工时过半的时刻，午休与段间空档不计工时
    [Theory]
    [InlineData("09:00", "18:30", null, null, "12:00", "13:30", "14:30")]
    [InlineData("08:00", "17:30", null, null, "12:00", "13:30", "12:00")]
    [InlineData("08:00", "11:50", "13:20", "17:30", null, null, "13:30")]
    public void Boundary_By_Work_Minutes_Is_Where_Half_Of_The_Net_Work_Has_Elapsed(string s0, string e0, string? s1, string? e1, string? lunchStart, string? lunchEnd, string boundary)
    {
        var shift = s1 == null ? Fixed((s0, e0)) : Fixed((s0, e0), (s1, e1!));
        if (lunchStart != null) shift.SetLunch(TimeSpan.Parse(lunchStart), TimeSpan.Parse(lunchEnd!));

        DayTimeline.Build(Sched(shift), shift, Split, Tz, 480, halfDayByWorkMinutes: true)!.HalfDayBoundaryUtc.ShouldBe(L(boundary));
    }

    [Fact] public void Fixed_Multi_Segment_Boundary_Is_Midpoint_Of_Largest_Gap()
    {
        var fx4 = DayTimeline.Build(Sched(Fixed(("08:00", "11:50"), ("13:20", "17:30"))), Fixed(("08:00", "11:50"), ("13:20", "17:30")), Split, Tz, 480)!;
        fx4.HalfDayBoundaryUtc.ShouldBe(L("12:35")); fx4.Segments.Count.ShouldBe(2); fx4.ScheduledMinutes.ShouldBe(480);
        fx4.Segments[1].Interval.ShouldBe(new UtcInterval(L("13:20"), L("17:30")));
        fx4.Morning.ShouldBe(new UtcInterval(L("08:00"), L("12:35"))); fx4.Afternoon.ShouldBe(new UtcInterval(L("12:35"), L("17:30")));

        var fx3 = Fixed(("08:00", "12:00"), ("13:00", "15:00"), ("15:30", "17:30"));
        DayTimeline.Build(Sched(fx3), fx3, Split, Tz, 480)!.HalfDayBoundaryUtc.ShouldBe(L("12:30"));

        var night = Fixed(("20:00", "1.02:00"), ("1.04:00", "1.08:00"));
        var nt = DayTimeline.Build(Sched(night), night, Split, Tz, 480)!;
        nt.HalfDayBoundaryUtc.ShouldBe(L("03:00", 1)); nt.ScheduledMinutes.ShouldBe(600); nt.Segments[0].Interval.End.ShouldBe(L("02:00", 1));
    }

    [Fact] public void Single_Segment_Uses_Setting_Or_Nominal_Midpoint_When_Setting_Outside()
    {
        var fx2 = Fixed(("08:00", "17:30"));
        DayTimeline.Build(Sched(fx2), fx2, Split, Tz, 480)!.HalfDayBoundaryUtc.ShouldBe(L("12:00"));
        DayTimeline.Build(Sched(fx2), fx2, new TimeSpan(12, 45, 0), Tz, 480)!.HalfDayBoundaryUtc.ShouldBe(L("12:45"));
        var night1 = Fixed(("20:00", "1.04:00"));
        DayTimeline.Build(Sched(night1), night1, Split, Tz, 480)!.HalfDayBoundaryUtc.ShouldBe(L("00:00", 1));
    }

    [Fact] public void Flexible_Builds_Nominal_And_Splits_Four_Punch_Shift_At_Lunch()
    {
        var fl = Shift.CreateFlexible(Guid.NewGuid(), null, "FL", "FL", 2, TimeSpan.FromHours(8), TimeSpan.FromHours(9), 570, null, null, 0, 0);
        var t = DayTimeline.Build(Sched(fl), fl, Split, Tz, 480)!;
        t.IsFlexible.ShouldBeTrue(); t.Nominal.ShouldBe(new UtcInterval(L("08:00"), L("18:30"))); t.FlexInEndUtc.ShouldBe(L("09:00"));
        t.Segments.Count.ShouldBe(1); t.Segments[0].Interval.ShouldBe(t.Nominal); t.HalfDayBoundaryUtc.ShouldBe(L("12:00")); t.ScheduledMinutes.ShouldBe(570); t.Lunch.ShouldBeNull();

        var fl4 = Shift.CreateFlexible(Guid.NewGuid(), null, "FL4", "FL4", 4, TimeSpan.FromHours(8), TimeSpan.FromHours(9), 510, TimeSpan.FromHours(12), TimeSpan.FromHours(13), 0, 0);
        var t4 = DayTimeline.Build(Sched(fl4), fl4, Split, Tz, 480)!;
        t4.Nominal.End.ShouldBe(L("18:30")); t4.Lunch.ShouldBe(new UtcInterval(L("12:00"), L("13:00")));
        t4.Segments.Select(s => s.Interval).ShouldBe(new[] { new UtcInterval(L("08:00"), L("12:00")), new UtcInterval(L("13:00"), L("18:30")) });
        t4.ScheduledMinutes.ShouldBe(510);
    }

    [Fact] public void Fixed_Single_Segment_Rest_Period_Is_Excluded_From_Scheduled_Minutes()
    {
        var shift = Fixed(("08:00", "17:30")).SetLunch(TimeSpan.FromHours(12), TimeSpan.FromHours(13.5));
        var t = DayTimeline.Build(Sched(shift), shift, Split, Tz, 480)!;
        t.ScheduledMinutes.ShouldBe(480);
        t.RestSet.TotalMinutes.ShouldBe(90);
        t.Nominal.ShouldBe(new UtcInterval(L("08:00"), L("17:30")));
    }

    [Fact] public void Rest_Period_Between_Segments_Is_Not_Deducted_Twice()
    {
        var shift = Fixed(("08:00", "11:50"), ("13:20", "17:30")).SetLunch(Parse("11:50"), Parse("13:20"));
        DayTimeline.Build(Sched(shift), shift, Split, Tz, 480)!.ScheduledMinutes.ShouldBe(480);
    }
}
