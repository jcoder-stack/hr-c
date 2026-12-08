using System;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Calculation;

public class MakeupMinutes_Tests
{
    private static DateTime Utc(int h, int m, int s = 0) => new(2026, 7, 11, h, m, s, DateTimeKind.Utc);

    private static MakeupRequest M(DateTime at, ImportedRequestStatus status)
    {
        var r = new MakeupRequest(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid().ToString("N"), null).SetDetails(new DateOnly(2026, 7, 11), null, null, at);
        r.SetStatus(status);
        return r;
    }

    [Fact]
    public void Splits_By_Status_To_The_Minute_And_An_Approved_Resubmission_Wins_The_Minute()
    {
        var minutes = MakeupMinutes.From(new[]
        {
            M(Utc(9, 30), ImportedRequestStatus.Revoked), M(Utc(9, 30, 45), ImportedRequestStatus.Approved),
            M(Utc(10, 0, 20), ImportedRequestStatus.Rejected),
            M(Utc(11, 0, 20), ImportedRequestStatus.Approved)
        });

        minutes.Approved.ShouldBe(new[] { Utc(9, 30), Utc(11, 0) }, ignoreOrder: true);
        minutes.Unapproved.ShouldBe(new[] { Utc(10, 0) });
    }
}
