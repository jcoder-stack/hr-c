using System;
using System.Linq;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComPresencePlannerTests
{
    private static readonly DateTime T0 = new(2026, 10, 1, 1, 0, 0, DateTimeKind.Utc);

    private static WeComMemberPresence Known(string account, bool missing = false)
    {
        var p = new WeComMemberPresence(Guid.NewGuid(), null, account, T0);
        if (missing) p.Missing(T0.AddDays(1));
        return p;
    }

    [Fact]
    public void New_account_is_reported_once_it_appears()
    {
        var plan = WeComPresencePlanner.Plan(new[] { Known("u001") }, new[] { "u001", "u002" });

        plan.NewAccounts.ShouldBe(new[] { "u002" });
        plan.NewlyMissing.ShouldBeEmpty();
    }

    [Fact]
    public void Account_that_just_disappeared_is_reported_missing()
    {
        var plan = WeComPresencePlanner.Plan(new[] { Known("u001"), Known("u002") }, new[] { "u001" });

        plan.NewlyMissing.ShouldBe(new[] { "u002" });
        plan.NewAccounts.ShouldBeEmpty();
    }

    [Fact]
    public void Account_already_missing_is_not_reported_again()
    {
        var plan = WeComPresencePlanner.Plan(new[] { Known("u001", missing: true) }, Array.Empty<string>());

        plan.NewlyMissing.ShouldBeEmpty();
        plan.NewAccounts.ShouldBeEmpty();
    }

    [Fact]
    public void Account_comparison_is_case_sensitive()
    {
        var plan = WeComPresencePlanner.Plan(new[] { Known("Zhang") }, new[] { "zhang" });

        plan.NewAccounts.ShouldBe(new[] { "zhang" });
        plan.NewlyMissing.ShouldBe(new[] { "Zhang" });
    }

    [Fact]
    public void Reappearing_account_clears_missing_and_can_go_missing_again()
    {
        var p = Known("u001", missing: true);
        p.MissingSinceUtc.ShouldNotBeNull();

        WeComPresencePlanner.Plan(new[] { p }, new[] { "u001" }).NewAccounts.ShouldBeEmpty();
        p.Seen(T0.AddDays(5));
        p.MissingSinceUtc.ShouldBeNull();
        p.LastSeenAtUtc.ShouldBe(T0.AddDays(5));
        p.FirstSeenAtUtc.ShouldBe(T0);

        WeComPresencePlanner.Plan(new[] { p }, Array.Empty<string>()).NewlyMissing.ShouldBe(new[] { "u001" });
    }

    [Fact]
    public void Missing_keeps_the_first_detection_time()
    {
        var p = Known("u001");
        p.Missing(T0.AddDays(1));
        p.Missing(T0.AddDays(2));

        p.MissingSinceUtc.ShouldBe(T0.AddDays(1));
    }

    // 上海 UTC+8：10/10 20:00Z 是本地 10/11 04:00
    private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    private static DateTime Utc(int month, int day, int hour) => new(2026, month, day, hour, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(10, 11, 1, 10, 11, 8, 1)]   // 同一本地日：只有一天
    [InlineData(10, 10, 1, 10, 11, 8, 2)]   // 跨两个本地日：两天
    [InlineData(10, 10, 20, 10, 11, 8, 1)]  // 上次同步 UTC 20:00 已是本地次日 04:00：与发现日同一天
    public void Possibly_incomplete_days_span_local_dates(int lm, int ld, int lh, int dm, int dd, int dh, int expectedDays)
    {
        var employee = new Employee(Guid.NewGuid(), null, "E").CorrectHireDate(new DateOnly(2026, 1, 1));

        var days = WeComPresencePlanner.PossiblyIncompleteDays(employee, Utc(lm, ld, lh), Utc(dm, dd, dh), Shanghai);

        days.Count.ShouldBe(expectedDays);
        days.Last().ShouldBe(new DateOnly(2026, 10, 11));
    }

    [Fact]
    public void Possibly_incomplete_days_only_include_days_the_employee_is_active()
    {
        var employee = new Employee(Guid.NewGuid(), null, "E").CorrectHireDate(new DateOnly(2026, 1, 1)).Terminate(new DateOnly(2026, 10, 10));

        var days = WeComPresencePlanner.PossiblyIncompleteDays(employee, Utc(10, 10, 1), Utc(10, 11, 8), Shanghai);

        days.ShouldBe(new[] { new DateOnly(2026, 10, 10) });
    }

    [Fact]
    public void Possibly_incomplete_days_are_empty_when_never_synced()
    {
        var employee = new Employee(Guid.NewGuid(), null, "E").CorrectHireDate(new DateOnly(2026, 1, 1));

        WeComPresencePlanner.PossiblyIncompleteDays(employee, null, Utc(10, 11, 8), Shanghai).ShouldBeEmpty();
    }
}
