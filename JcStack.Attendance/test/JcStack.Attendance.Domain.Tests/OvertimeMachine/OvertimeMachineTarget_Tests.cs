using System;
using System.Linq;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.OvertimeMachine;

public class OvertimeMachineTarget_Tests
{
    /// <summary>2026 年 11 月大小周：周日休，7 日、21 日两个周六也休，共 23 个工作日。</summary>
    private static DayKind KindOf(int day) => new DateOnly(2026, 11, day).DayOfWeek switch
    {
        DayOfWeek.Sunday => DayKind.RestDay,
        DayOfWeek.Saturday when day is 7 or 21 => DayKind.RestDay,
        _ => DayKind.ScheduledWorkday
    };

    [Theory]
    [InlineData(9, 30, 18)]
    [InlineData(10, 30, 17)]
    [InlineData(11, 30, 16)]
    [InlineData(1, 10, 7)]
    public void Target_is_prorated_by_workdays_while_employed(int hired, int left, int own)
    {
        var workdays = OvertimeMachineTarget.CountWorkdays(Enumerable.Range(1, 30).Select(d => (d >= hired && d <= left, (DayKind?)KindOf(d))));

        workdays.ShouldBe(new MonthWorkdays(own, 23));
        new OvertimeMachineTarget(16m, workdays).Hours.ShouldBe(16m * own / 23);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DayKind.RestDay)]
    public void Unknown_day_or_month_without_workdays_cannot_be_prorated(DayKind? kind)
        => OvertimeMachineTarget.CountWorkdays(new[] { (true, kind), (false, DayKind.RestDay) }).ShouldBeNull();
}
