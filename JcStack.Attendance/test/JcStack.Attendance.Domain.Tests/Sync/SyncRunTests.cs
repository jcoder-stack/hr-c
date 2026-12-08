using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class SyncRunTests
{
    private static readonly DateTime T0 = new(2026, 10, 10, 1, 0, 0, DateTimeKind.Utc);
    private static readonly SyncRunCounts Zero = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>只有对接、新建、标离职这类明细时不需要 HR 处理，不能显示成部分成功。</summary>
    [Theory]
    [InlineData(new SyncRunItemType[0], SyncRunStatus.Succeeded)]
    [InlineData(new[] { SyncRunItemType.Linked, SyncRunItemType.Created, SyncRunItemType.MarkedLeft }, SyncRunStatus.Succeeded)]
    [InlineData(new[] { SyncRunItemType.AccountCreated, SyncRunItemType.AccountDeactivated, SyncRunItemType.AccountReactivated }, SyncRunStatus.Succeeded)]
    [InlineData(new[] { SyncRunItemType.AccountCreated, SyncRunItemType.AccountNameTaken }, SyncRunStatus.PartiallySucceeded)]
    [InlineData(new[] { SyncRunItemType.AccountNoEmployeeNo }, SyncRunStatus.PartiallySucceeded)]
    [InlineData(new[] { SyncRunItemType.AccountFailed }, SyncRunStatus.PartiallySucceeded)]
    [InlineData(new[] { SyncRunItemType.Linked, SyncRunItemType.EmployeeUnmatched }, SyncRunStatus.PartiallySucceeded)]
    [InlineData(new[] { SyncRunItemType.Created, SyncRunItemType.WeComAccountRebound }, SyncRunStatus.PartiallySucceeded)]
    public void Only_attention_items_make_a_run_partially_succeeded(SyncRunItemType[] types, SyncRunStatus expected)
    {
        var run = new SyncRun(Guid.NewGuid(), null, SyncSource.OaDirectory, SyncTrigger.Manual, SyncMode.Preview, null, T0);
        foreach (var type in types) run.AddItem(Guid.NewGuid(), new SyncRunItemDraft(type, "p1", "J001", null, "x"));

        run.Complete(T0.AddMinutes(1), Zero);

        run.Status.ShouldBe(expected);
    }

    [Fact]
    public void Start_moves_a_queued_run_to_running_and_resets_the_start_time()
    {
        var run = SyncRun.CreateQueued(Guid.NewGuid(), null, "2026-10", Guid.NewGuid(), T0);
        run.Status.ShouldBe(SyncRunStatus.Queued);
        run.PeriodCode.ShouldBe("2026-10");

        run.Start(T0.AddMinutes(5));

        run.Status.ShouldBe(SyncRunStatus.Running);
        run.StartedAtUtc.ShouldBe(T0.AddMinutes(5));
    }

    [Theory]
    [InlineData(SyncRunStatus.Running)]
    [InlineData(SyncRunStatus.Succeeded)]
    [InlineData(SyncRunStatus.Failed)]
    public void Start_is_refused_unless_the_run_is_queued(SyncRunStatus from)
    {
        var run = SyncRun.CreateQueued(Guid.NewGuid(), null, "2026-10", null, T0);
        run.Start(T0);
        if (from == SyncRunStatus.Succeeded) run.CompleteWeCom(T0, new WeComSyncCounts(0, 0, 0, 0, 0, 0, 0, 0, 0));
        if (from == SyncRunStatus.Failed) run.Fail(T0, "x");

        Should.Throw<InvalidOperationException>(() => run.Start(T0.AddMinutes(1)));
    }

    [Theory]
    [InlineData(SyncRunItemType.NeedsFileUpload)]
    [InlineData(SyncRunItemType.AccountNotMatched)]
    public void New_period_items_need_attention(SyncRunItemType type)
    {
        var run = SyncRun.CreateQueued(Guid.NewGuid(), null, "2026-10", null, T0);
        run.Start(T0);
        run.AddItem(Guid.NewGuid(), new SyncRunItemDraft(type, null, null, null, "x"));

        run.CompleteWeCom(T0.AddMinutes(1), new WeComSyncCounts(0, 0, 0, 0, 0, 0, 0, 0, 0));

        run.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
    }

    [Fact]
    public void SetPeriodCounts_records_coverage()
    {
        var run = SyncRun.CreateQueued(Guid.NewGuid(), null, "2026-10", null, T0);
        run.SetPeriodCounts(8, 10);
        (run.CoveredEmployees, run.RosterActiveEmployees).ShouldBe((8, 10));
    }
}
