using System;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Directory;

public class UnboundAccount_Tests
{
    private static DateOnly D(int month, int day) => new(2026, month, day);

    private static UnboundAccount New(string account = "zhangyi001")
        => new(Guid.NewGuid(), null, account, new[] { "张一" }, D(8, 3), D(8, 10), UnboundAccountReason.NotInRoster);

    [Fact]
    public void Observe_Merges_Names_And_Extends_The_Date_Range()
    {
        var account = New();

        account.Observe(new[] { "张一", "张壹" }, D(8, 1), D(8, 5), UnboundAccountReason.NotInRoster);

        account.SeenNames.ShouldBe(new[] { "张一", "张壹" });
        account.FirstSeen.ShouldBe(D(8, 1));
        account.LastSeen.ShouldBe(D(8, 10));
    }

    [Fact]
    public void Ignore_Is_Refused_Twice_And_For_A_Bound_Account_But_An_Ignored_One_Can_Be_Bound()
    {
        var account = New().Ignore();

        Should.Throw<BusinessException>(() => account.Ignore())
            .Code.ShouldBe(AttendanceErrorCodes.UnboundAccountAlreadyIgnored);

        account.MarkBound(Guid.NewGuid());
        account.Status.ShouldBe(UnboundAccountStatus.Bound);
        Should.Throw<BusinessException>(() => account.Ignore())
            .Code.ShouldBe(AttendanceErrorCodes.UnboundAccountAlreadyBound);
    }

    [Fact]
    public void Reopen_Returns_A_Bound_Account_To_Pending()
    {
        var account = New();
        account.MarkBound(Guid.NewGuid());

        account.Reopen();

        account.Status.ShouldBe(UnboundAccountStatus.Pending);
        account.BoundEmployeeId.ShouldBeNull();
    }
}
