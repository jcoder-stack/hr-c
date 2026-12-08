using System;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class ExpiredRequestFilter_Tests
{
    private static readonly TimeZoneInfo Cst = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");

    [Fact]
    public void A_Request_Spanning_Two_Periods_Only_Loses_The_Days_Whose_Cutoff_Has_Passed()
    {
        var lookup = new MakeupCutoffLookup(new[] { new PeriodRange("2026-01", new(2026, 1, 1), new(2026, 1, 31)), new PeriodRange("2026-02", new(2026, 2, 1), new(2026, 2, 28)) }, 1, 3, Cst);
        var trip = new BusinessTripRequest(Guid.NewGuid(), null, Guid.NewGuid(), "TR-1", null);
        // 当地 2026-02-05 提交：1 月的截止是 2 月 4 日 00:00，已过；2 月的截止在 3 月，未到
        trip.SetApprovalInfo(new DateTime(2026, 2, 5, 1, 0, 0, DateTimeKind.Utc), null, null, null);

        ExpiredRequestFilter.Split(new[] { trip }, new DateOnly(2026, 1, 30), lookup.CutoffUtcFor).Expired.ShouldBe(1);
        ExpiredRequestFilter.Split(new[] { trip }, new DateOnly(2026, 2, 2), lookup.CutoffUtcFor).Kept.ShouldHaveSingleItem();
    }

    [Fact]
    public void A_Request_Without_Submission_Time_Is_Never_Expired()
    {
        var lookup = new MakeupCutoffLookup(new[] { new PeriodRange("2026-01", new(2026, 1, 1), new(2026, 1, 31)) }, 1, 0, Cst);
        var hrCreated = new OutingRequest(Guid.NewGuid(), null, Guid.NewGuid(), "COR-1", null);

        ExpiredRequestFilter.Split(new[] { hrCreated }, new DateOnly(2026, 1, 10), lookup.CutoffUtcFor).Kept.ShouldHaveSingleItem();
    }
}
