using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComRosterComparison_Tests
{
    private static readonly DateOnly From = new(2026, 10, 1);
    private static readonly DateOnly To = new(2026, 10, 31);
    private static readonly DateOnly Today = new(2026, 11, 6);

    private static Employee Staff(string name, string? account, DateOnly? hire = null, DateOnly? leave = null)
    {
        var e = new Employee(Guid.NewGuid(), null, name);
        if (hire is { } h) e.CorrectHireDate(h);
        if (account != null) e.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        if (leave is { } l) e.Terminate(l);
        return e;
    }

    private static WeComMemberPresence Present(string account) => new(Guid.NewGuid(), null, account, new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc));

    private static WeComMemberPresence Gone(string account, DateTime missingSinceUtc)
    {
        var p = Present(account);
        p.Missing(missingSinceUtc);
        return p;
    }

    private static DateTime Utc(int month, int day, int hour = 2) => new(2026, month, day, hour, 0, 0, DateTimeKind.Utc);

    private static WeComRosterDiff Compare(IReadOnlyList<Employee> employees, IReadOnlyList<WeComMemberPresence> presences,
        IReadOnlySet<string>? ignored = null, TimeZoneInfo? tz = null)
        => WeComRosterComparison.Compare(employees, presences, ignored ?? new HashSet<string>(), From, To, Today, tz ?? TimeZoneInfo.Utc);

    [Fact]
    public void Active_employee_whose_account_vanished_during_the_period_is_listed()
    {
        var e = Staff("a", "u1");
        Compare(new[] { e }, new[] { Gone("u1", Utc(10, 20)) }).RosterActiveNotInContacts.ShouldBe(new[] { e });
    }

    [Fact]
    public void Active_employee_whose_account_never_appeared_is_listed()
    {
        var e = Staff("a", "u1");
        Compare(new[] { e }, Array.Empty<WeComMemberPresence>()).RosterActiveNotInContacts.ShouldBe(new[] { e });
    }

    [Fact]
    public void Active_employee_without_a_bound_account_is_listed()
    {
        var e = Staff("a", null);
        Compare(new[] { e }, Array.Empty<WeComMemberPresence>()).RosterActiveNotInContacts.ShouldBe(new[] { e });
    }

    [Fact]
    public void Account_missing_only_after_the_period_still_counts_as_in_contacts()
    {
        var e = Staff("a", "u1");
        Compare(new[] { e }, new[] { Gone("u1", Utc(11, 2)) }).RosterActiveNotInContacts.ShouldBeEmpty();
    }

    [Fact]
    public void Missing_date_is_judged_in_the_tenant_time_zone()
    {
        // 10/31 17:00 UTC 在 +8 区已是 11/1：周期末账号仍在通讯录里
        var e = Staff("a", "u1");
        var taipei = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(8), "t", "t");
        Compare(new[] { e }, new[] { Gone("u1", Utc(10, 31, 17)) }, tz: taipei).RosterActiveNotInContacts.ShouldBeEmpty();
        Compare(new[] { e }, new[] { Gone("u1", Utc(10, 31, 17)) }).RosterActiveNotInContacts.ShouldBe(new[] { e });
    }

    [Fact]
    public void Employee_who_left_in_the_period_is_not_expected_in_contacts()
    {
        var e = Staff("a", "u1", leave: new DateOnly(2026, 10, 20));
        Compare(new[] { e }, new[] { Gone("u1", Utc(10, 21)) }).RosterActiveNotInContacts.ShouldBeEmpty();
    }

    [Fact]
    public void Employee_still_employed_at_period_end_is_listed_even_if_the_account_vanished_earlier()
    {
        var e = Staff("a", "u1", leave: new DateOnly(2026, 11, 3));
        Compare(new[] { e }, new[] { Gone("u1", Utc(10, 25)) }).RosterActiveNotInContacts.ShouldBe(new[] { e });
    }

    [Fact]
    public void Employee_present_in_contacts_is_not_listed()
    {
        var e = Staff("a", "u1");
        var diff = Compare(new[] { e }, new[] { Present("u1") });
        diff.RosterActiveNotInContacts.ShouldBeEmpty();
        diff.ContactNotOnRoster.ShouldBeEmpty();
    }

    [Fact]
    public void Employee_hired_after_the_period_is_not_expected_in_contacts()
    {
        var e = Staff("a", null, hire: new DateOnly(2026, 11, 1));
        Compare(new[] { e }, Array.Empty<WeComMemberPresence>()).RosterActiveNotInContacts.ShouldBeEmpty();
    }

    [Fact]
    public void Contact_with_no_bound_employee_is_listed_without_an_employee()
    {
        var diff = Compare(Array.Empty<Employee>(), new[] { Present("u9") });
        var item = diff.ContactNotOnRoster.ShouldHaveSingleItem();
        (item.Account, item.Employee).ShouldBe(("u9", null));
    }

    [Fact]
    public void Ignored_contact_is_not_listed()
    {
        Compare(Array.Empty<Employee>(), new[] { Present("u9") }, new HashSet<string> { "u9" }).ContactNotOnRoster.ShouldBeEmpty();
    }

    [Fact]
    public void Ignoring_does_not_hide_a_contact_bound_to_a_left_employee()
    {
        var e = Staff("a", "u1", leave: new DateOnly(2026, 10, 20));
        var item = Compare(new[] { e }, new[] { Present("u1") }, new HashSet<string> { "u1" }).ContactNotOnRoster.ShouldHaveSingleItem();
        item.Employee.ShouldBe(e);
    }

    [Fact]
    public void Contact_bound_to_an_employee_hired_after_the_period_is_not_listed()
    {
        var e = Staff("a", "u1", hire: new DateOnly(2026, 11, 1));
        Compare(new[] { e }, new[] { Present("u1") }).ContactNotOnRoster.ShouldBeEmpty();
    }

    [Fact]
    public void Account_gone_from_contacts_is_not_a_contact_difference()
    {
        Compare(Array.Empty<Employee>(), new[] { Gone("u9", Utc(10, 10)) }).ContactNotOnRoster.ShouldBeEmpty();
    }
}
