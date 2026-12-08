using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class IntervalSet_Tests
{
    private static DateTime T(int h, int m = 0) => new(2026, 1, 5, h, m, 0, DateTimeKind.Utc);
    private static UtcInterval I(int h1, int m1, int h2, int m2) => new(T(h1, m1), T(h2, m2));

    [Fact] public void Should_Normalize_Sort_Merge_And_Drop_Empty()
    {
        var set = IntervalSet.Of(I(13, 0, 14, 0), I(8, 0, 10, 0), I(9, 30, 11, 0), I(11, 0, 12, 0), I(15, 0, 15, 0));
        set.Select(x => (x.Start.Hour, x.End.Hour)).ShouldBe(new[] { (8, 12), (13, 14) });
        set.TotalMinutes.ShouldBe(300);
    }

    [Fact] public void Should_Union_Intersect_And_Subtract()
    {
        var a = IntervalSet.Of(I(8, 0, 12, 0), I(13, 0, 17, 0));
        var b = IntervalSet.Of(I(11, 0, 14, 0));
        a.Union(b).TotalMinutes.ShouldBe(540);
        a.Intersect(b).Select(x => (x.Start.Hour, x.End.Hour)).ShouldBe(new[] { (11, 12), (13, 14) });
        a.Subtract(b).Select(x => (x.Start.Hour, x.End.Hour)).ShouldBe(new[] { (8, 11), (14, 17) });
        a.Intersect(I(10, 0, 10, 30)).TotalMinutes.ShouldBe(30);
        IntervalSet.Empty.Subtract(a).IsEmpty.ShouldBeTrue();
        a.Subtract(IntervalSet.Empty).TotalMinutes.ShouldBe(480);
    }

    [Fact] public void Should_Skip_Forward_And_Backward_Over_Covered_Time()
    {
        var cover = IntervalSet.Of(I(8, 0, 10, 0), I(16, 0, 17, 30));
        cover.SkipForwardFrom(T(8)).ShouldBe(T(10));
        cover.SkipForwardFrom(T(9, 15)).ShouldBe(T(10));
        cover.SkipForwardFrom(T(10)).ShouldBe(T(10));
        cover.SkipBackwardFrom(T(17, 30)).ShouldBe(T(16));
        cover.SkipBackwardFrom(T(16)).ShouldBe(T(16));
        cover.SkipBackwardFrom(T(12)).ShouldBe(T(12));
        cover.Contains(T(9, 59)).ShouldBeTrue(); cover.Contains(T(10)).ShouldBeFalse();
    }
}
