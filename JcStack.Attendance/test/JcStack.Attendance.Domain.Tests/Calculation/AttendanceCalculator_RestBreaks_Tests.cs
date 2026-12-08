using System;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;
using static JcStack.Attendance.Calculation.CalculationScenario;

namespace JcStack.Attendance.Calculation;

/// <summary>班内休息段不打卡、不计工时，请假、外出、出差、加班扣它与扣午休同一口径。</summary>
public class AttendanceCalculator_RestBreaks_Tests
{
    private static readonly DurationPolicy Actual = new(0, 1, RoundingMode.Up, DeductLunch: true);
    private static CalculationScenario Group1(DurationPolicy? leave = null)
        => For(BREAKS()).Ladder(null, null, null, null).Rule(LeaveType.Personal, new LeaveRule(leave ?? Actual, LeaveDurationBasis.ScheduledWorkdays)).OutingPolicy(Actual).TripPolicy(Actual);

    [Fact]
    public void Four_punches_make_an_eight_hour_day()
    {
        var f = Group1().Punches("08:00", "11:40", "13:00", "17:40").Run().Figures;

        (f.ScheduledMinutes, f.TotalWorkMinutes, f.IssueFlags).ShouldBe((480, 480, AttendanceIssueFlags.None));
    }

    [Theory]
    [InlineData("09:00", "11:00", 110)]
    [InlineData("15:00", "16:00", 50)]
    [InlineData("10:00", "10:10", 0)]
    [InlineData("08:00", "17:40", 480)]
    public void Leave_minutes_exclude_the_breaks_it_covers(string from, string to, int minutes)
        => Group1().Leave(from, to).Run().AppliedRequests.Single().EffectiveMinutes.ShouldBe(minutes);

    [Fact]
    public void Breaks_follow_the_lunch_deduction_switch()
        => Group1(Actual with { DeductLunch = false }).Leave("09:00", "11:00").Run().AppliedRequests.Single().EffectiveMinutes.ShouldBe(120);

    [Fact]
    public void Outings_and_trips_exclude_the_breaks()
    {
        Group1().Outing("09:00", "11:00").Run().Figures.OutingMinutes.ShouldBe(110);
        Group1().TripWholeDay().Run().Figures.BusinessTripMinutes.ShouldBe(480);
    }

    [Theory]
    [InlineData(1, true, 240, 240)]
    [InlineData(1, false, 210, 270)]
    [InlineData(2, true, 240, 240)]
    [InlineData(2, false, 220, 260)]
    public void Half_day_leave_is_four_hours_only_when_split_by_work_minutes(int group, bool byWorkMinutes, int morning, int afternoon)
    {
        int Minutes(DayPart part)
        {
            var s = For(group == 1 ? BREAKS() : BREAKS2()).Rule(LeaveType.Personal, new LeaveRule(Actual, LeaveDurationBasis.ScheduledWorkdays)).LeaveHalfDay(part);
            if (byWorkMinutes) s.HalfDayByWorkMinutes();
            return s.Run().AppliedRequests.Single().EffectiveMinutes;
        }

        (Minutes(DayPart.Morning), Minutes(DayPart.Afternoon)).ShouldBe((morning, afternoon));
    }

    // 对半分界 13:30：下午请半天中午就走，段首到 13:30 是旷工；上午请半天 13:30 前到岗不算迟到
    [Theory]
    [InlineData(1, DayPart.Afternoon, "08:00", "11:40", 30, 0)]
    [InlineData(2, DayPart.Afternoon, "08:00", "11:50", 20, 0)]
    [InlineData(1, DayPart.Morning, "13:15", "17:40", 0, 0)]
    [InlineData(1, DayPart.Morning, "13:40", "17:40", 0, 10)]
    public void Breaks_do_not_move_the_half_day_boundary(int group, DayPart part, string checkIn, string checkOut, int absent, int late)
    {
        var f = For(group == 1 ? BREAKS() : BREAKS2()).Ladder(null, null, null, null).HalfDayByWorkMinutes().LeaveHalfDay(part).Punches(checkIn, checkOut).Run().Figures;

        (f.AbsentMinutes, f.LateMinutes).ShouldBe((absent, late));
    }

    [Theory]
    [InlineData("10:05", 120)]
    [InlineData("10:10", 120)]
    [InlineData("10:20", 130)]
    public void Lateness_excludes_the_break(string checkIn, int late)
        => Group1().Punches(checkIn, "11:40", "13:00", "17:40").Run().Figures.LateMinutes.ShouldBe(late);

    [Fact]
    public void Leaving_before_the_afternoon_break_is_early_by_the_work_left()
        => Group1().Punches("08:00", "11:40", "13:00", "15:00").Run().Figures.EarlyLeaveMinutes.ShouldBe(150);

    [Fact]
    public void Returning_at_the_end_of_a_break_after_leave_is_not_late()
    {
        var f = Group1().Leave("08:00", "10:00").Punches("10:10", "11:40", "13:00", "17:40").Run().Figures;

        (f.LateMinutes, f.AbsentMinutes, f.LeaveMinutes, f.TotalWorkMinutes).ShouldBe((0, 0, 120, 360));
    }

    [Fact]
    public void Minimum_leave_is_padded_past_the_break()
    {
        // 起步 1 小时：09:30–10:00 的假补到 10:40，10:00–10:10 的休息不算在内
        var f = Group1(Actual with { MinimumMinutes = 60 }).Leave("09:30", "10:00").Punches("08:00", "09:30", "10:40", "11:40", "13:00", "17:40").Run().Figures;

        (f.LeaveMinutes, f.AbsentMinutes).ShouldBe((60, 0));
    }

    [Fact]
    public void Leaves_separated_only_by_a_break_count_as_one()
        => Group1(Actual with { MinimumMinutes = 60 }).Leave("09:30", "10:00").Leave("10:10", "10:40").Run().Figures.LeaveMinutes.ShouldBe(60);

    [Fact]
    public void Rest_day_overtime_excludes_the_breaks()
        => Group1().AsKind(DayKind.RestDay).Overtime("17:40", 1, RoundingMode.Down).Punches("08:00", "11:40", "13:00", "17:40").Run().Figures.OvertimeMinutes.ShouldBe(480);
}
