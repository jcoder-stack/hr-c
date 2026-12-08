using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Schedule;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.OvertimeMachine;

public class OvertimeMachineTrend_Tests
{
    private static DateOnly Nov(int day) => new(2026, 11, day);

    /// <summary>1–5、8–12 号是工作日，其余是休息日；<paramref name="hired"/> 之前不在职。</summary>
    private static IEnumerable<(DateOnly, bool, DayKind?)> Month(int hired = 1, int? unknown = null)
        => Enumerable.Range(1, 14).Select(d => (Nov(d), d >= hired,
            d == unknown ? null : (DayKind?)(d is >= 1 and <= 5 or >= 8 and <= 12 ? DayKind.ScheduledWorkday : DayKind.RestDay)));

    [Theory]
    [InlineData(480, 10, 20, 960)]
    [InlineData(0, 10, 20, 0)]
    [InlineData(100, 3, 21, 700)]
    [InlineData(200, 0, 20, null)]
    public void Projects_by_elapsed_own_workdays(int minutesSoFar, int elapsed, int workdays, int? expected)
        => OvertimeMachineTrend.ProjectMinutes(minutesSoFar, new OvertimeMachineProgress(elapsed, workdays)).ShouldBe(expected);

    [Theory]
    [InlineData(1, 4, 4, 10)]
    [InlineData(8, 9, 2, 5)]
    // 休息日不计入两边
    [InlineData(1, 7, 5, 10)]
    public void Counts_elapsed_and_all_own_workdays(int hired, int lastElapsed, int elapsed, int workdays)
        => OvertimeMachineTrend.CountProgress(Month(hired), Nov(lastElapsed)).ShouldBe(new OvertimeMachineProgress(elapsed, workdays));

    [Fact]
    public void Unknown_employed_day_or_month_without_workdays_cannot_be_counted()
    {
        OvertimeMachineTrend.CountProgress(Month(unknown: 13), Nov(4)).ShouldBeNull();
        OvertimeMachineTrend.CountProgress(Month(hired: 13), Nov(14)).ShouldBeNull();
        // 不在职的日子不知道是不是工作日不影响
        OvertimeMachineTrend.CountProgress(Month(hired: 8, unknown: 3), Nov(9)).ShouldBe(new OvertimeMachineProgress(2, 5));
    }

    [Theory]
    [InlineData(480, true)]
    [InlineData(479, false)]
    public void Projection_is_compared_with_the_target_like_reached(int minutesSoFar, bool reached)
        => new OvertimeMachineTarget(16m, null).IsReached(OvertimeMachineTrend.ProjectMinutes(minutesSoFar, new OvertimeMachineProgress(10, 20))!.Value).ShouldBe(reached);
}
