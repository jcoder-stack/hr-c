using System;
using System.Linq;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class RequestOverlaps_Tests
{
    private static DateTime T(int h, int m = 0) => new(2026, 1, 5, h, m, 0, DateTimeKind.Utc);
    private static IntervalSet S(int h1, int h2) => IntervalSet.Of(new UtcInterval(T(h1), T(h2)));
    private static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    [Fact] public void Higher_Kind_Takes_The_Overlap_Whatever_The_Id_Order()
    {
        var overlaps = RequestOverlaps.Resolve(new[]
        {
            new RequestCover(Id(1), RequestKind.Outing, S(9, 12)),
            new RequestCover(Id(2), RequestKind.Leave, S(11, 14))
        });

        var o = overlaps.ShouldHaveSingleItem();
        (o.CountedId, o.DroppedId, o.Span.Start, o.Span.End).ShouldBe((Id(2), Id(1), T(11), T(12)));
    }

    [Fact] public void Same_Kind_Overlap_Goes_To_The_Smaller_Id()
    {
        var overlaps = RequestOverlaps.Resolve(new[]
        {
            new RequestCover(Id(9), RequestKind.Leave, S(9, 12)),
            new RequestCover(Id(3), RequestKind.Leave, S(10, 11))
        });

        var o = overlaps.ShouldHaveSingleItem();
        (o.CountedId, o.DroppedId).ShouldBe((Id(3), Id(9)));
    }

    [Fact] public void A_Span_Covered_By_Two_Higher_Requests_Goes_Only_To_The_Highest()
    {
        var overlaps = RequestOverlaps.Resolve(new[]
        {
            new RequestCover(Id(1), RequestKind.Leave, S(9, 13)),
            new RequestCover(Id(2), RequestKind.Outing, S(10, 13)),
            new RequestCover(Id(3), RequestKind.BusinessTrip, S(12, 18))
        });

        overlaps.Select(o => (o.CountedId, o.DroppedId, o.Span.Start.Hour, o.Span.End.Hour)).ShouldBe(new[]
        {
            (Id(1), Id(3), 12, 13),
            (Id(1), Id(2), 10, 13)
        });
    }

    [Fact] public void Touching_Requests_Do_Not_Overlap()
    {
        RequestOverlaps.Resolve(new[]
        {
            new RequestCover(Id(1), RequestKind.Leave, S(9, 12)),
            new RequestCover(Id(2), RequestKind.Outing, S(12, 14))
        }).ShouldBeEmpty();
    }
}
