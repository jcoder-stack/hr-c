using System;
using System.Linq;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>半天假勤按班次工时对半：企微的 0.5 天是半个班次工时，不是午休的哪一边。</summary>
public class AttendanceCalculator_HalfDayByWorkMinutes_Tests
{
    // 9:00–18:30、午休 12:00–13:30：对半的分界在 14:30；按午休切时上午 3 小时、下午 5 小时
    [Theory]
    [InlineData(true, DayPart.Afternoon, "09:00", "14:30", 240, 240)]
    [InlineData(true, DayPart.Morning, "14:30", "18:30", 240, 240)]
    [InlineData(false, DayPart.Afternoon, "09:00", "12:00", 300, 180)]
    [InlineData(false, DayPart.Morning, "13:30", "18:30", 180, 300)]
    public void Half_day_leave_covers_half_of_the_work_minutes_when_configured(bool byWorkMinutes, DayPart part, string checkIn, string checkOut, int leaveMinutes, int workMinutes)
    {
        var scenario = For(OFFICE9()).LeaveHalfDay(part).Punches(checkIn, checkOut);
        if (byWorkMinutes) scenario.HalfDayByWorkMinutes();

        var r = scenario.Run();

        r.AppliedRequests.Single().RawMinutes.ShouldBe(leaveMinutes); r.Figures.TotalWorkMinutes.ShouldBe(workMinutes);
        r.Figures.LateMinutes.ShouldBe(0); r.Figures.EarlyLeaveMinutes.ShouldBe(0); r.Figures.AbsentMinutes.ShouldBe(0);
    }

    [Fact]
    public void Leaving_at_the_lunch_break_on_an_afternoon_half_day_is_an_hour_short()
    {
        // 下午请了半天，要上到 14:30；13:30 午休一结束就走，早走的 1 小时照考勤组的早退规则判（记早退还是折旷工由阶梯定）
        var r = For(OFFICE9()).HalfDayByWorkMinutes().LeaveHalfDay(DayPart.Afternoon).Punches("09:00", "13:30").Run();

        r.Segments.Single().DepartureAdvanceMinutes.ShouldBe(60); r.AppliedRequests.Single().RawMinutes.ShouldBe(240);
        (r.Figures.EarlyLeaveMinutes + r.Figures.AbsentMinutes).ShouldBe(60);
    }

    [Fact]
    public void Half_day_trips_follow_the_same_boundary()
    {
        var r = For(OFFICE9()).HalfDayByWorkMinutes().Trip(DayPart.Afternoon).Punches("09:00", "14:30").Run();

        r.Figures.BusinessTripMinutes.ShouldBe(240); r.Figures.EarlyLeaveMinutes.ShouldBe(0);
    }
}
