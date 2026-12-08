using System;
using System.Linq;
using JcStack.Attendance.Periods;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Settlement;

public class ClosedRange_Tests
{
    private static readonly ClosedRange Jul = new(new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31), "2026-07", new DateTime(2026, 8, 5, 0, 0, 0, DateTimeKind.Utc));
    private static readonly ClosedRange Jun = new(new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30), "2026-06");
    private static readonly ClosedRange[] Closed = { Jun, Jul };

    [Fact]
    public void Contains_Returns_The_Period_Only_When_The_Whole_Range_Falls_Inside()
    {
        Closed.Contains(new DateOnly(2026, 7, 20), new DateOnly(2026, 7, 25))!.Code.ShouldBe("2026-07");
        Closed.Contains(new DateOnly(2026, 7, 31), new DateOnly(2026, 8, 3)).ShouldBeNull();
        Closed.Contains(new DateOnly(2026, 6, 29), new DateOnly(2026, 7, 2)).ShouldBeNull();
    }

    [Fact]
    public void Intersecting_Lists_Every_Period_The_Range_Touches()
    {
        Closed.Intersecting(new DateOnly(2026, 6, 29), new DateOnly(2026, 7, 2)).Select(r => r.Code).ShouldBe(new[] { "2026-06", "2026-07" });
        Closed.Intersecting(new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 3)).ShouldBeEmpty();
    }
}
