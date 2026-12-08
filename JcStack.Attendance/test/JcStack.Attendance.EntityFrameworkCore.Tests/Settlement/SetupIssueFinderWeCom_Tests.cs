using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Sync;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class SetupIssueFinderWeCom_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly DateTime T0 = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);

    private async Task<AttendancePeriod> SeedPeriodAsync()
    {
        var period = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(period));
        return period;
    }

    private Task SeedRunAsync(string code, bool succeeded)
    {
        var run = SyncRun.CreateQueued(Guid.NewGuid(), null, code, null, T0);
        run.Start(T0);
        if (succeeded) run.CompleteWeCom(T0.AddMinutes(1), new WeComSyncCounts(0, 0, 0, 0, 0, 0, 0, 0, 0));
        else run.Fail(T0.AddMinutes(1), "boom");
        return WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().InsertAsync(run));
    }

    private Task SeedPresencesAsync(params (string Account, bool Missing)[] accounts)
        => WithUnitOfWorkAsync(async () =>
        {
            var repo = GetRequiredService<IWeComMemberPresenceRepository>();
            foreach (var (account, missing) in accounts)
            {
                var p = new WeComMemberPresence(Guid.NewGuid(), null, account, T0);
                if (missing) p.Missing(new DateTime(2026, 8, 20, 2, 0, 0, DateTimeKind.Utc));
                await repo.InsertAsync(p);
            }
        });

    private Task<SetupIssueScan> FindAsync(AttendancePeriod period, SetupIssueType? type = null, Guid[]? filter = null)
        => WithUnitOfWorkAsync(() => GetRequiredService<SetupIssueFinder>().FindAsync(period, type, filter));

    [Fact]
    public async Task Inspection_lists_differences_after_a_full_sync()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "in_contacts", "vanished", "left_but_listed");
        await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<IEmployeeRepository>();
            var leaver = (await employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, new[] { "left_but_listed" })).Single();
            await employees.UpdateAsync(leaver.Terminate(new DateOnly(2026, 8, 10)));
            await GetRequiredService<IUnboundAccountRepository>().InsertAsync(
                new UnboundAccount(Guid.NewGuid(), null, "stranger", new[] { "陌生人" }, new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 2), UnboundAccountReason.NotInRoster));
            var ignored = new UnboundAccount(Guid.NewGuid(), null, "ignored_one", new[] { "忽略" }, new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 2), UnboundAccountReason.NotInRoster);
            ignored.Ignore();
            await GetRequiredService<IUnboundAccountRepository>().InsertAsync(ignored);
        });
        await SeedRunAsync("2026-08", succeeded: true);
        await SeedPresencesAsync(("in_contacts", false), ("vanished", true), ("left_but_listed", false), ("stranger", false), ("ignored_one", false));
        var period = await SeedPeriodAsync();

        var items = (await FindAsync(period)).Items;

        items.Where(i => i.Type == SetupIssueType.RosterActiveNotInContacts).Select(i => i.WeComAccount).ShouldContain("vanished");
        items.Where(i => i.Type == SetupIssueType.RosterActiveNotInContacts).Select(i => i.WeComAccount).ShouldNotContain("in_contacts");
        var contacts = items.Where(i => i.Type == SetupIssueType.ContactNotOnRoster).ToList();
        contacts.Select(i => i.WeComAccount).ShouldBe(new[] { "left_but_listed", "stranger" }, ignoreOrder: true);
        contacts.Single(i => i.WeComAccount == "stranger").EmployeeId.ShouldBeNull();
        contacts.Single(i => i.WeComAccount == "stranger").SeenNames.ShouldBe(new[] { "陌生人" });
        contacts.Single(i => i.WeComAccount == "left_but_listed").EmployeeName.ShouldBe("left_but_listed");

        // 巡检快照用同一份扫描结果计数
        await GetRequiredService<IPeriodAppService>().InspectAsync("2026-08");
        var counts = (await GetRequiredService<IPeriodAppService>().GetAsync("2026-08")).SetupIssues;
        counts[SetupIssueType.ContactNotOnRoster].ShouldBe(2);
        counts[SetupIssueType.RosterActiveNotInContacts].ShouldBe(items.Count(i => i.Type == SetupIssueType.RosterActiveNotInContacts));
    }

    [Fact]
    public async Task No_full_sync_means_no_differences()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "vanished");
        await SeedPresencesAsync(("vanished", true), ("stranger", false));
        await SeedRunAsync("2026-08", succeeded: false);
        var period = await SeedPeriodAsync();

        var items = (await FindAsync(period)).Items;

        items.ShouldNotContain(i => i.Type == SetupIssueType.RosterActiveNotInContacts || i.Type == SetupIssueType.ContactNotOnRoster);
    }

    [Fact]
    public async Task Employee_filter_omits_contacts_not_on_roster()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "vanished");
        await SeedRunAsync("2026-08", succeeded: true);
        await SeedPresencesAsync(("vanished", true), ("stranger", false));
        var period = await SeedPeriodAsync();
        var id = (await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().GetListByExternalIdsAsync(ExternalIdProvider.WeCom, new[] { "vanished" }))).Single().Id;

        var items = (await FindAsync(period, null, new[] { id })).Items;

        items.ShouldNotContain(i => i.Type == SetupIssueType.ContactNotOnRoster);
        items.Where(i => i.Type == SetupIssueType.RosterActiveNotInContacts).ShouldHaveSingleItem().EmployeeId.ShouldBe(id);
    }

    private static DateOnly Aug(int day) => new(2026, 8, day);

    private async Task<Guid> SeedInferredLeaverAsync(DateOnly leaveDate, DateOnly detectedOn)
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "gone");
        return await ChangeGoneAsync(e => e.TerminateByWeCom(leaveDate, detectedOn));
    }

    private Task<Guid> ChangeGoneAsync(Action<Employee> change) => WithUnitOfWorkAsync(async () =>
    {
        var employees = GetRequiredService<IEmployeeRepository>();
        var e = (await employees.GetListByExternalIdsAsync(ExternalIdProvider.WeCom, new[] { "gone" }, includeDetails: true)).Single();
        change(e);
        await employees.UpdateAsync(e);
        return e.Id;
    });

    private async Task<SetupIssueDto?> LeaveToConfirmAsync(AttendancePeriod period)
        => (await FindAsync(period)).Items.SingleOrDefault(i => i.Type == SetupIssueType.LeaveToConfirm);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inferred_leave_is_listed_until_confirmed_or_undone(bool confirmed)
    {
        var id = await SeedInferredLeaverAsync(Aug(20), Aug(21));
        var period = await SeedPeriodAsync();

        var row = (await LeaveToConfirmAsync(period)).ShouldNotBeNull();
        (row.EmployeeId, row.WeComAccount, row.GapFrom, row.GapTo).ShouldBe((id, "gone", Aug(20), Aug(21)));

        await ChangeGoneAsync(e => { if (confirmed) e.Terminate(Aug(18)); else e.SeenInWeCom(); });

        (await LeaveToConfirmAsync(period)).ShouldBeNull();
    }

    [Theory]
    // 周期之前标的，本期没有排班
    [InlineData("2026-07-15", false, false)]
    // 周期之后才发现，本期有他的排班
    [InlineData("2026-09-10", true, true)]
    [InlineData("2026-09-10", false, false)]
    public async Task Leave_found_outside_the_period_is_listed_only_when_the_period_schedules_him(string found, bool scheduled, bool listed)
    {
        var id = await SeedInferredLeaverAsync(DateOnly.Parse(found), DateOnly.Parse(found));
        var period = await SeedPeriodAsync();
        if (scheduled)
            await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeDayScheduleRepository>().InsertAsync(
                new EmployeeDaySchedule(Guid.NewGuid(), null, id, Aug(3),
                    new ScheduleDecision(DayKind.ScheduledWorkday, Guid.NewGuid(), null, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, T0.AddDays(-29), T0.AddDays(-28)))));

        (await LeaveToConfirmAsync(period) != null).ShouldBe(listed);
    }

    [Fact]
    public async Task Closed_period_does_not_list_leaves_to_confirm()
    {
        await SeedInferredLeaverAsync(Aug(20), Aug(21));
        var period = await SeedPeriodAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            var periods = GetRequiredService<IAttendancePeriodRepository>();
            var stored = await periods.GetAsync(period.Id);
            stored.Close(null, T0, 480);
            await periods.UpdateAsync(stored);
        });

        (await LeaveToConfirmAsync(period)).ShouldBeNull();
    }

    [Fact]
    public async Task Inferred_leaver_is_not_listed_a_second_time_as_missing_from_contacts()
    {
        await SeedInferredLeaverAsync(Aug(31), Aug(31));
        await SeedRunAsync("2026-08", succeeded: true);
        await SeedPresencesAsync(("gone", true));
        var period = await SeedPeriodAsync();

        var mine = (await FindAsync(period)).Items.Where(i => i.WeComAccount == "gone").Select(i => i.Type).ToList();

        mine.ShouldContain(SetupIssueType.LeaveToConfirm);
        mine.ShouldNotContain(SetupIssueType.RosterActiveNotInContacts);
    }
}
