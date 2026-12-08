using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class SyncRunRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly ISyncRunRepository _repository;

    public SyncRunRepository_Tests() => _repository = GetRequiredService<ISyncRunRepository>();

    private static readonly DateTime T0 = new(2026, 10, 10, 1, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task SyncRun_round_trips_with_items_and_latest_query()
    {
        var older = new SyncRun(Guid.NewGuid(), null, SyncSource.OaDirectory, SyncTrigger.Scheduled, SyncMode.Apply, null, T0);
        older.Complete(T0.AddMinutes(1), new SyncRunCounts(1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

        var newer = new SyncRun(Guid.NewGuid(), null, SyncSource.OaDirectory, SyncTrigger.Manual, SyncMode.Apply, Guid.NewGuid(), T0.AddHours(1));
        newer.AddItem(Guid.NewGuid(), new SyncRunItemDraft(SyncRunItemType.OaPersonUnmatched, "p1", "J001", null, "没有对应员工"));
        newer.AddItem(Guid.NewGuid(), new SyncRunItemDraft(SyncRunItemType.WeComAccountConflict, "p2", "J002", "wx-a", "账号冲突"));
        newer.AddItem(Guid.NewGuid(), new SyncRunItemDraft(SyncRunItemType.MissingHireDate, "p3", null, null, new string('x', AttendanceConsts.MaxRemarkLength + 50)));
        newer.Complete(T0.AddHours(1).AddMinutes(2), new SyncRunCounts(2, 3, 1, 4, 5, 6, 7, 8, 9, 10, 11, 12));

        var preview = new SyncRun(Guid.NewGuid(), null, SyncSource.OaDirectory, SyncTrigger.Manual, SyncMode.Preview, null, T0.AddHours(2));
        preview.Complete(T0.AddHours(2).AddMinutes(1), new SyncRunCounts(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));

        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(older);
            await _repository.InsertAsync(newer);
            await _repository.InsertAsync(preview);
        });

        var latest = await WithUnitOfWorkAsync(() => _repository.FindLatestAsync(SyncSource.OaDirectory, SyncMode.Apply,
            new[] { SyncRunStatus.Succeeded, SyncRunStatus.PartiallySucceeded }));

        latest.ShouldNotBeNull();
        latest.Id.ShouldBe(newer.Id);
        latest.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
        latest.Items.Count.ShouldBe(3);
        latest.Items.Max(i => i.Message.Length).ShouldBe(AttendanceConsts.MaxRemarkLength);
        (latest.DepartmentsCreated, latest.EmployeesLinked, latest.AccountConflicts).ShouldBe((2, 6, 12));

        var page = await WithUnitOfWorkAsync(() => _repository.GetPagedListAsync(SyncSource.OaDirectory, 0, 10));
        page.Select(r => r.Id).ShouldBe(new[] { preview.Id, newer.Id, older.Id });
        (await WithUnitOfWorkAsync(() => _repository.GetCountAsync(SyncSource.OaDirectory))).ShouldBe(3);
    }

    [Fact]
    public async Task Failed_run_keeps_clipped_reason_and_is_skipped_by_succeeded_filter()
    {
        var failed = new SyncRun(Guid.NewGuid(), null, SyncSource.OaDirectory, SyncTrigger.Scheduled, SyncMode.Apply, null, T0);
        failed.Fail(T0.AddMinutes(1), new string('e', AttendanceConsts.MaxRemarkLength + 10));
        await WithUnitOfWorkAsync(() => _repository.InsertAsync(failed));

        var onlySucceeded = await WithUnitOfWorkAsync(() => _repository.FindLatestAsync(SyncSource.OaDirectory, SyncMode.Apply,
            new[] { SyncRunStatus.Succeeded, SyncRunStatus.PartiallySucceeded }));
        onlySucceeded.ShouldBeNull();

        var any = await WithUnitOfWorkAsync(() => _repository.FindLatestAsync(SyncSource.OaDirectory, null, null));
        any!.Status.ShouldBe(SyncRunStatus.Failed);
        any.FailureReason!.Length.ShouldBe(AttendanceConsts.MaxRemarkLength);
    }

    [Fact]
    public async Task Period_and_active_queries_follow_period_code_and_status()
    {
        var oct1 = SyncRun.CreateQueued(Guid.NewGuid(), null, "2026-10", null, T0);
        oct1.Start(T0);
        oct1.CompleteWeCom(T0.AddMinutes(1), new WeComSyncCounts(0, 0, 0, 0, 0, 0, 0, 0, 0));
        var oct2 = SyncRun.CreateQueued(Guid.NewGuid(), null, "2026-10", null, T0.AddHours(1));
        oct2.Start(T0.AddHours(1));
        oct2.AddItem(Guid.NewGuid(), new SyncRunItemDraft(SyncRunItemType.NeedsFileUpload, null, null, null, "x"));
        oct2.SetPeriodCounts(3, 4);
        oct2.CompleteWeCom(T0.AddHours(1).AddMinutes(1), new WeComSyncCounts(0, 0, 0, 0, 0, 0, 0, 0, 0));
        var sep = SyncRun.CreateQueued(Guid.NewGuid(), null, "2026-09", null, T0.AddHours(2));
        sep.Start(T0.AddHours(2));
        sep.Fail(T0.AddHours(2).AddMinutes(1), "boom");
        var queued = SyncRun.CreateQueued(Guid.NewGuid(), null, "2026-11", null, T0.AddHours(3));
        var running = new SyncRun(Guid.NewGuid(), null, SyncSource.WeComAttendance, SyncTrigger.Manual, SyncMode.Apply, null, T0.AddHours(4));

        await WithUnitOfWorkAsync(async () =>
        {
            foreach (var r in new[] { oct1, oct2, sep, queued, running }) await _repository.InsertAsync(r);
        });

        var latest = await WithUnitOfWorkAsync(() => _repository.FindLatestForPeriodAsync("2026-10"));
        latest!.Id.ShouldBe(oct2.Id);
        latest.Items.Count.ShouldBe(1);
        (latest.CoveredEmployees, latest.RosterActiveEmployees).ShouldBe((3, 4));
        (await WithUnitOfWorkAsync(() => _repository.FindLatestForPeriodAsync("2026-08"))).ShouldBeNull();

        (await WithUnitOfWorkAsync(() => _repository.FindLatestSucceededForPeriodAsync("2026-10")))!.Id.ShouldBe(oct2.Id);
        (await WithUnitOfWorkAsync(() => _repository.FindLatestSucceededForPeriodAsync("2026-09"))).ShouldBeNull();
        (await WithUnitOfWorkAsync(() => _repository.AnySucceededForPeriodAsync("2026-10"))).ShouldBeTrue();
        (await WithUnitOfWorkAsync(() => _repository.AnySucceededForPeriodAsync("2026-09"))).ShouldBeFalse();

        var runningIds = (await WithUnitOfWorkAsync(() => _repository.GetRunningListAsync(SyncSource.WeComAttendance))).Select(r => r.Id);
        runningIds.ShouldBe(new[] { running.Id });
        var activeIds = (await WithUnitOfWorkAsync(() => _repository.GetActiveListAsync(SyncSource.WeComAttendance))).Select(r => r.Id);
        activeIds.OrderBy(x => x).ShouldBe(new[] { queued.Id, running.Id }.OrderBy(x => x));
    }
}
