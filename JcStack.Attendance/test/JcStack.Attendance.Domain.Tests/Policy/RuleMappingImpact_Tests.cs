using System;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Policy;

public class RuleMappingImpact_Tests
{
    private static readonly Guid Sales = Guid.NewGuid();
    private static readonly Guid Office = Guid.NewGuid();

    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static DateOnly? N(string? s) => s == null ? null : DateOnly.Parse(s);

    private static RuleMappingState? State(Guid? group, string? from, string? to = null)
        => from == null ? null : new RuleMappingState(group, D(from), N(to));

    [Theory]
    // 新建：只看新区间，一直有效则到最后
    [InlineData(null, null, null, "2026-11-03", null, null, "2026-11-03", "9999-12-31")]
    // 改：新旧两个区间合起来
    [InlineData("2026-10-01", "2026-10-31", null, "2026-11-01", "2026-11-30", null, "2026-10-01", "2026-11-30")]
    // 删：只看旧区间
    [InlineData("2026-10-01", "2026-10-31", null, null, null, null, "2026-10-01", "2026-10-31")]
    // 起点在封账里：从最后一个封账日次日起
    [InlineData("2026-09-01", null, "office", "2026-09-01", null, "2026-10-31", "2026-11-01", "9999-12-31")]
    // 全在封账里：什么都不用做
    [InlineData("2026-09-01", "2026-09-30", null, null, null, "2026-10-31", null, null)]
    // 登记没变：什么都不用做
    [InlineData("2026-10-01", null, null, "2026-10-01", null, null, null, null)]
    public void Regeneration_range_covers_old_and_new_dates_after_the_last_closed_day(string? oldFrom, string? oldTo, string? newGroup,
        string? newFrom, string? newTo, string? lastClosed, string? expectedFrom, string? expectedTo)
    {
        var before = State(Sales, oldFrom, oldTo);
        var after = State(newGroup == "office" ? Office : Sales, newFrom, newTo);

        var range = RuleMappingImpact.RegenerationRange(before, after, N(lastClosed));

        range.ShouldBe(expectedFrom == null ? null : (D(expectedFrom), D(expectedTo!)));
    }

    [Theory]
    [InlineData("2026-11-03", "9999-12-31", "2026-11-05", "2026-11-03", "2026-11-05")]
    [InlineData("2026-11-03", "2026-11-04", "2026-11-05", "2026-11-03", "2026-11-04")]
    // 最后一次观测在区间开始之前：没有要重算的日子
    [InlineData("2026-11-03", "9999-12-31", "2026-11-01", null, null)]
    public void Recalculation_stops_at_the_last_observed_day(string from, string to, string lastObserved, string? expectedFrom, string? expectedTo)
    {
        var range = RuleMappingImpact.RecalculationRange((D(from), D(to)), D(lastObserved));

        range.ShouldBe(expectedFrom == null ? null : (D(expectedFrom), D(expectedTo!)));
    }

    [Theory]
    [InlineData("2026-06-28", null, "2026-06-28")]
    [InlineData("2026-06-28", "2026-10-31", "2026-11-01")]
    // 封账在最早规则段之前：从规则段起
    [InlineData("2026-06-28", "2026-05-31", "2026-06-28")]
    public void Rebuild_starts_after_the_last_closed_day_or_at_the_first_span(string firstSpanDay, string? lastClosed, string expectedFrom)
    {
        RuleMappingImpact.RebuildRange(D(firstSpanDay), N(lastClosed)).ShouldBe((D(expectedFrom), DateOnly.MaxValue));
    }
}
