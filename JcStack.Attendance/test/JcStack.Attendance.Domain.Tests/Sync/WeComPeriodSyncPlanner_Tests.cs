using System;
using System.Linq;
using JcStack.Attendance.Directory;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComPeriodSyncPlanner_Tests
{
    private static readonly DateOnly Oct = new(2026, 10, 1);

    private static DateOnly Date(string value) => DateOnly.Parse(value);

    private static (PeriodSyncBlock Block, DateOnly? From, DateOnly? To) Evaluate(bool configured = true, string? syncFrom = "2026-10-01",
        string periodFrom = "2026-10-01", string periodTo = "2026-10-31", bool closed = false, string today = "2026-10-15")
        => WeComPeriodSyncPlanner.Evaluate(configured, syncFrom is null ? null : Date(syncFrom), Date(periodFrom), Date(periodTo), closed, Date(today));

    [Fact]
    public void Range_runs_from_period_start_to_today()
    {
        Evaluate().ShouldBe((PeriodSyncBlock.None, Date("2026-10-01"), Date("2026-10-15")));
    }

    [Fact]
    public void Range_start_is_not_earlier_than_sync_from()
    {
        Evaluate(syncFrom: "2026-10-10").From.ShouldBe(Date("2026-10-10"));
    }

    [Theory]
    [InlineData(false, "2026-10-01", "2026-10-15", false, PeriodSyncBlock.NotConfigured)]
    [InlineData(true, null, "2026-10-15", false, PeriodSyncBlock.NotConfigured)]
    [InlineData(true, "2026-10-01", "2026-11-05", true, PeriodSyncBlock.PeriodClosed)]
    [InlineData(true, "2026-11-01", "2026-11-05", false, PeriodSyncBlock.BeforeSyncFrom)]
    // 周期已开始，但开始同步日期还没到
    [InlineData(true, "2026-10-20", "2026-10-15", false, PeriodSyncBlock.BeforeSyncFrom)]
    [InlineData(true, "2026-10-01", "2026-09-20", false, PeriodSyncBlock.PeriodNotStarted)]
    // 同时满足时报排在前面的原因
    [InlineData(false, null, "2026-10-15", true, PeriodSyncBlock.NotConfigured)]
    [InlineData(true, "2026-11-01", "2026-11-05", true, PeriodSyncBlock.PeriodClosed)]
    public void Blocked_with_the_first_matching_reason_and_no_range(bool configured, string? syncFrom, string today, bool closed, PeriodSyncBlock expected)
    {
        Evaluate(configured, syncFrom, closed: closed, today: today).ShouldBe((expected, (DateOnly?)null, (DateOnly?)null));
    }

    [Fact]
    public void A_month_without_a_roster_does_not_block_the_sync()
    {
        // 判定不看花名册：同步的是当前在职的人，花名册导入后再更新入职与离职
        Evaluate(periodFrom: "2026-09-26", periodTo: "2026-10-25", syncFrom: "2026-09-26").Block.ShouldBe(PeriodSyncBlock.None);
    }

    [Theory]
    // 11 月还没导：算缺
    [InlineData("2026-11-01", "2026-11-30", "2026-11-15", "2026-11-01")]
    // 跨月周期，10 月有、11 月没有
    [InlineData("2026-10-26", "2026-11-25", "2026-11-15", "2026-11-01")]
    // 周期后半段的月份还没开始，不算缺
    [InlineData("2026-10-26", "2026-11-25", "2026-10-28", "")]
    // 早于第一份花名册的月份不算缺
    [InlineData("2026-08-01", "2026-08-31", "2026-11-15", "")]
    public void Months_already_started_without_a_roster_are_missing(string from, string to, string today, string expected)
    {
        var missing = RosterPresence.MissingMonths(Date(from), Date(to), Date(today), new DateOnly(2026, 9, 1), new[] { new DateOnly(2026, 9, 1), Oct });

        missing.ShouldBe(expected.Length == 0 ? Array.Empty<DateOnly>() : new[] { Date(expected) });
    }

    [Fact]
    public void A_tenant_that_never_imported_a_roster_has_no_missing_months()
    {
        RosterPresence.MissingMonths(Oct, Date("2026-10-31"), Date("2026-11-15"), null, Array.Empty<DateOnly>()).ShouldBeEmpty();
    }

    private static Employee Bound(string name, string? account, string? leave = null)
    {
        var e = new Employee(Guid.NewGuid(), null, name);
        if (account != null) e.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, account);
        if (leave != null) e.Terminate(Date(leave));
        return e;
    }

    private static PeriodSyncPeople Select(Employee[] employees, params WeComMember[] members)
        => WeComPeriodSyncPlanner.SelectPeople(employees, members, Date("2026-10-01"), Date("2026-10-31"));

    [Fact]
    public void Bound_people_are_covered_whether_or_not_contacts_list_them()
    {
        var listed = Bound("甲", "u001");
        var unlisted = Bound("丙", "u003");

        var people = Select(new[] { listed, unlisted }, new WeComMember("u001", "甲"), new WeComMember("u002", "乙"));

        people.Covered.Select(c => (c.Employee, c.Account)).ShouldBe(new[] { (listed, "u001"), (unlisted, "u003") });
        people.NeedsFile.ShouldBeEmpty();
    }

    [Fact]
    public void People_already_found_gone_need_a_file_even_when_contacts_list_them()
    {
        var gone = Bound("甲", "u001").TerminateByWeCom(Date("2026-10-20"), Date("2026-10-20"));

        var people = Select(new[] { gone }, new WeComMember("u001", "甲"));

        people.Covered.ShouldBeEmpty();
        people.NeedsFile.ShouldBe(new[] { gone });
    }

    [Fact]
    public void Unbound_employee_without_a_same_name_member_needs_a_file()
    {
        var e = Bound("甲", null);

        var people = Select(new[] { e }, new WeComMember("u002", "乙"));

        people.Covered.ShouldBeEmpty();
        people.NeedsFile.ShouldBe(new[] { e });
    }

    [Fact]
    public void Unbound_employee_with_a_same_name_member_is_left_to_the_roster_mismatch_list()
    {
        var e = Bound("甲", null);

        // 括号注记规整后同名
        var people = Select(new[] { e }, new WeComMember("u009", "甲（市场部）"));

        people.Covered.ShouldBeEmpty();
        people.NeedsFile.ShouldBeEmpty();
    }

    [Fact]
    public void Employee_whose_employment_does_not_overlap_is_left_out()
    {
        var bound = Bound("甲", "u001", "2026-09-30");
        var unbound = Bound("乙", null, "2026-09-30");

        var people = Select(new[] { bound, unbound }, new WeComMember("u001", "甲"));

        people.Covered.ShouldBeEmpty();
        people.NeedsFile.ShouldBeEmpty();
    }
}
