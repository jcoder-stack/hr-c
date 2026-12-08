using System;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.McpKeys;

public class McpKey_Tests
{
    private static readonly DateTime Now = new(2026, 9, 29, 8, 0, 0, DateTimeKind.Utc);

    private static McpKey New(DateTime? expiresAt = null)
        => new(Guid.NewGuid(), null, Guid.NewGuid(), "我的 WorkBuddy", new string('a', McpKeyConsts.HashLength), "hrc_abcdefgh", expiresAt);

    [Fact]
    public void Status_Is_Expired_At_The_Exact_Expiry_Instant_And_Never_Without_Expiry()
    {
        New().StatusAt(Now.AddYears(10)).ShouldBe(McpKeyStatus.Usable);

        var key = New(Now);

        key.StatusAt(Now.AddTicks(-1)).ShouldBe(McpKeyStatus.Usable);
        key.StatusAt(Now).ShouldBe(McpKeyStatus.Expired);
    }

    [Fact]
    public void Revoked_Wins_Over_Expired_And_Revoking_Twice_Keeps_The_First_Record()
    {
        var key = New(Now.AddDays(-1));
        var first = Guid.NewGuid();

        key.Revoke(first, Now);
        key.Revoke(Guid.NewGuid(), Now.AddHours(1));

        key.StatusAt(Now).ShouldBe(McpKeyStatus.Revoked);
        key.RevokedBy.ShouldBe(first);
        key.RevokedAt.ShouldBe(Now);
    }
}
