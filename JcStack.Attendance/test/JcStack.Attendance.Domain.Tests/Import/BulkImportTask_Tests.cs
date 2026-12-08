using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Import.Formats;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Import;

public class BulkImportTask_Tests
{
    private static readonly DateOnly Sep = new(2026, 9, 1);

    private static FileClassification Recognized(params ImportKind[] kinds)
        => new(FileRecognition.Recognized, kinds.Select(k => new RecognizedPart(k, k.ToString(), Array.Empty<string>(), null)).ToList(), new[] { "s" }, Array.Empty<string>(), null);

    /// <summary>按上传顺序加文件并识别，返回各文件的导入项 Id。</summary>
    private static (BulkImportTask Task, List<Guid> Items) Build(DateOnly? month, params FileClassification[] files)
        => Build(month, BulkImportTask.DefaultRecalculatePeriods(month), files);

    private static (BulkImportTask Task, List<Guid> Items) Build(DateOnly? month, IEnumerable<string> periods, params FileClassification[] files)
    {
        var task = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, month, periods, startImmediately: false);
        var items = new List<Guid>();
        foreach (var c in files)
        {
            var fileId = Guid.NewGuid();
            task.AddFile(fileId, "f.xlsx", Guid.NewGuid().ToString("N"), 10, "blob");
            var ids = c.Parts.Select(_ => Guid.NewGuid()).ToList();
            task.Recognize(fileId, c, ids);
            items.AddRange(ids);
        }
        return (task, items);
    }

    private static void Preview(BulkImportTask task, Guid itemId, DateTime? latestCompleted = null)
        => task.RecordItemPreview(itemId, new ItemPreview(1, Sep, Sep.AddDays(29), 0, latestCompleted, Sep));

    [Fact]
    public void Execution_Order_Is_Roster_Then_Schedule_Then_Punch_Then_Approvals_Oldest_Export_First()
    {
        var (task, ids) = Build(Sep, Recognized(ImportKind.Leave), Recognized(ImportKind.Punch), Recognized(ImportKind.Leave), Recognized(ImportKind.HrRoster), Recognized(ImportKind.Schedule), Recognized(ImportKind.Leave));
        Preview(task, ids[0], new DateTime(2026, 10, 2));
        Preview(task, ids[2], new DateTime(2026, 9, 2));
        Preview(task, ids[5], null);   // 没有任何审批完成时间的排在同类最前

        task.AssignExecutionOrder();

        task.Items.OrderBy(i => i.ExecutionOrder).Select(i => i.Id).ShouldBe(new[] { ids[3], ids[4], ids[1], ids[5], ids[2], ids[0] });
    }

    [Fact]
    public void Execution_Order_Puts_Overtime_Clerk_Sheets_And_Flexible_Hours_After_Punch()
    {
        var (task, ids) = Build(Sep, Recognized(ImportKind.OvertimeMachine), Recognized(ImportKind.Punch), Recognized(ImportKind.FrontlineSheet), Recognized(ImportKind.Overtime));

        task.AssignExecutionOrder();

        task.Items.OrderBy(i => i.ExecutionOrder).Select(i => i.Id).ShouldBe(new[] { ids[1], ids[3], ids[2], ids[0] });
    }

    [Fact]
    public void Blockers_Cover_Rosters_Month_And_Empty_Sets()
    {
        Build(Sep).Task.GetBlockers(true).ShouldBe(new[] { BulkImportBlocker.NothingToImport });
        Build(Sep, Recognized(ImportKind.HrRoster), Recognized(ImportKind.HrRoster)).Task.GetBlockers(true).ShouldContain(BulkImportBlocker.MultipleRosters);
        Build(null, Recognized(ImportKind.HrRoster)).Task.GetBlockers(true).ShouldContain(BulkImportBlocker.MonthMissing);
        Build(Sep, Recognized(ImportKind.Punch)).Task.GetBlockers(rosterEverImported: false).ShouldBe(new[] { BulkImportBlocker.RosterNeverImported });
        Build(Sep, Recognized(ImportKind.Punch)).Task.GetBlockers(rosterEverImported: true).ShouldBeEmpty();
    }

    [Fact]
    public void A_Failed_Roster_Preview_Blocks_Start()
    {
        var (task, ids) = Build(Sep, Recognized(ImportKind.HrRoster));
        task.RecordRosterPreview(ids[0], Guid.NewGuid(), "文件格式无效");
        task.CompletePreview(task.GetBlockers(true));

        Should.Throw<BusinessException>(() => task.Start(task.GetBlockers(true))).Code.ShouldBe(AttendanceErrorCodes.BulkImportBlocked);
    }

    [Fact]
    public void Start_Is_Only_Allowed_From_Awaiting_Confirmation()
    {
        var (task, _) = Build(Sep, Recognized(ImportKind.Punch));
        Should.Throw<BusinessException>(() => task.Start(Array.Empty<BulkImportBlocker>())).Code.ShouldBe(AttendanceErrorCodes.BulkImportInvalidState);

        task.CompletePreview(Array.Empty<BulkImportBlocker>());
        task.Start(Array.Empty<BulkImportBlocker>());
        Should.Throw<BusinessException>(() => task.Start(Array.Empty<BulkImportBlocker>())).Code.ShouldBe(AttendanceErrorCodes.BulkImportInvalidState);
    }

    [Fact]
    public void Start_Immediately_Skips_Confirmation_Only_Without_Blockers()
    {
        var blocked = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Directory, Sep, new[] { "2026-09" }, startImmediately: true);
        blocked.CompletePreview(new[] { BulkImportBlocker.NothingToImport });
        blocked.Status.ShouldBe(BulkImportStatus.AwaitingConfirmation);

        var clear = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Directory, Sep, new[] { "2026-09" }, startImmediately: true);
        clear.CompletePreview(Array.Empty<BulkImportBlocker>());
        clear.Status.ShouldBe(BulkImportStatus.Importing);
    }

    [Fact]
    public void Changing_The_Month_Reruns_The_Roster_Preview()
    {
        var (task, ids) = Build(Sep, Recognized(ImportKind.HrRoster));
        Preview(task, ids[0]);
        task.RecordRosterPreview(ids[0], Guid.NewGuid(), null);
        task.CompletePreview(Array.Empty<BulkImportBlocker>());

        task.ChangeOptions(Sep.AddMonths(-1), new[] { "2026-09" }).ShouldBeTrue();

        task.Status.ShouldBe(BulkImportStatus.Previewing);
        task.ItemsAwaitingRosterPreview().Select(i => i.Id).ShouldBe(new[] { ids[0] });
        // 预览还在跑时不接受再改
        Should.Throw<BusinessException>(() => task.ChangeOptions(Sep, Array.Empty<string>())).Code.ShouldBe(AttendanceErrorCodes.BulkImportInvalidState);
    }

    [Fact]
    public void Changing_The_Month_Reruns_The_Clerk_Sheet_Preview_Only()
    {
        var (task, ids) = Build(Sep, Recognized(ImportKind.FrontlineSheet), Recognized(ImportKind.Punch));
        task.RecordItemPreviewFailure(ids[0], "是 2026年8月 的表");
        Preview(task, ids[1]);
        task.CompletePreview(Array.Empty<BulkImportBlocker>());

        task.ChangeOptions(Sep.AddMonths(-1), new[] { "2026-09" }).ShouldBeTrue();

        var clerk = task.Items.Single(i => i.Id == ids[0]);
        (clerk.Previewed, clerk.PreviewFailure).ShouldBe((false, (string?)null));
        task.Items.Single(i => i.Id == ids[1]).Previewed.ShouldBeTrue();
    }

    [Fact]
    public void A_Failed_Roster_Stops_The_Task_And_Marks_The_Rest_Not_Run()
    {
        var (task, ids) = Build(Sep, Recognized(ImportKind.HrRoster), Recognized(ImportKind.Punch));
        task.AssignExecutionOrder();
        task.CompletePreview(Array.Empty<BulkImportBlocker>());
        task.Start(Array.Empty<BulkImportBlocker>());

        var roster = task.NextItem()!;
        task.BeginItem(roster.Id, Guid.NewGuid());
        task.FailItem(roster.Id, "导入失败");

        task.Status.ShouldBe(BulkImportStatus.Stopped);
        task.Items.Single(i => i.Id == ids[1]).Outcome.ShouldBe(BulkImportItemOutcome.NotRunStopped);
        task.NextItem().ShouldBeNull();
    }

    [Fact]
    public void A_Retried_Item_Keeps_Its_First_Batch_Id()
    {
        var (task, _) = Build(Sep, Recognized(ImportKind.Punch));
        task.AssignExecutionOrder();
        task.CompletePreview(Array.Empty<BulkImportBlocker>());
        task.Start(Array.Empty<BulkImportBlocker>());
        var item = task.NextItem()!;
        var first = Guid.NewGuid();

        task.BeginItem(item.Id, first).ShouldBe(first);
        task.BeginItem(item.Id, Guid.NewGuid()).ShouldBe(first);
    }

    [Fact]
    public void A_Non_Roster_Failure_Completes_Without_Recalculation()
    {
        var (task, _) = Build(Sep, Recognized(ImportKind.Punch), Recognized(ImportKind.Leave));
        task.AssignExecutionOrder();
        task.CompletePreview(Array.Empty<BulkImportBlocker>());
        task.Start(Array.Empty<BulkImportBlocker>());
        var punch = task.NextItem()!; task.BeginItem(punch.Id, Guid.NewGuid()); task.FailItem(punch.Id, "格式无效");
        var leave = task.NextItem()!; task.BeginItem(leave.Id, Guid.NewGuid()); task.CompleteItem(leave.Id);

        task.FinishImports(DateTime.UtcNow, new[] { new PlannedPeriod("2026-09", Sep, Sep.AddDays(29), null) }, new[] { Guid.NewGuid() });

        task.Status.ShouldBe(BulkImportStatus.Completed);
        task.Periods.Single().Skip.ShouldBe(BulkImportPeriodSkip.FileFailed);
    }

    private static BulkImportTask Imported(params string[] periods)
    {
        var task = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, Sep, periods.Length == 0 ? new[] { "2026-09" } : periods, startImmediately: false);
        var fileId = Guid.NewGuid();
        task.AddFile(fileId, "f.xlsx", "h", 10, "blob");
        task.Recognize(fileId, Recognized(ImportKind.Punch), new[] { Guid.NewGuid() });
        task.AssignExecutionOrder();
        task.CompletePreview(Array.Empty<BulkImportBlocker>());
        task.Start(Array.Empty<BulkImportBlocker>());
        var punch = task.NextItem()!; task.BeginItem(punch.Id, Guid.NewGuid());
        return task;
    }

    [Fact]
    public void Discard_Is_Refused_While_Importing_But_Allowed_Once_The_Imports_Are_Done()
    {
        var importing = Imported();
        Should.Throw<BusinessException>(() => importing.Discard()).Code.ShouldBe(AttendanceErrorCodes.BulkImportInvalidState);

        var waiting = Imported();
        waiting.CompleteItem(waiting.Items.Single().Id);
        waiting.FinishImports(DateTime.UtcNow, new[] { new PlannedPeriod("2026-09", Sep, Sep.AddDays(29), null) }, new[] { Guid.NewGuid() });
        waiting.Status.ShouldBe(BulkImportStatus.WaitingForJobs);
        waiting.Discard();
        waiting.Status.ShouldBe(BulkImportStatus.Discarded);

        var recalculating = Imported();
        recalculating.CompleteItem(recalculating.Items.Single().Id);
        recalculating.FinishImports(DateTime.UtcNow, new[] { new PlannedPeriod("2026-09", Sep, Sep.AddDays(29), null) }, new[] { Guid.NewGuid() });
        recalculating.BeginRecalculation(DateTime.UtcNow, waitTimedOut: false);
        recalculating.Discard();
        recalculating.Status.ShouldBe(BulkImportStatus.Discarded);
    }

    [Fact]
    public void Imports_Whose_Periods_Cannot_Be_Planned_Complete_And_Ask_For_A_Manual_Recalculation()
    {
        var task = Imported();
        task.CompleteItem(task.Items.Single().Id);

        task.FinishImportsWithoutPlan(DateTime.UtcNow);

        task.Status.ShouldBe(BulkImportStatus.Completed);
        task.Periods.ShouldBeEmpty();
        task.StopReason.ShouldNotBeNull();
    }

    [Fact]
    public void Recalculation_Completes_Once_Every_Period_Has_A_Run_Or_A_Skip()
    {
        var (task, _) = Build(Sep, Recognized(ImportKind.Punch));
        task.AssignExecutionOrder();
        task.CompletePreview(Array.Empty<BulkImportBlocker>());
        task.Start(Array.Empty<BulkImportBlocker>());
        var punch = task.NextItem()!; task.BeginItem(punch.Id, Guid.NewGuid()); task.CompleteItem(punch.Id);
        var aug = Guid.NewGuid(); var sep = Guid.NewGuid();
        task.FinishImports(DateTime.UtcNow, new[]
        {
            new PlannedPeriod("2026-08", Sep.AddMonths(-1), Sep.AddDays(-1), BulkImportPeriodSkip.Closed),
            new PlannedPeriod("2026-09", Sep, Sep.AddDays(29), null)
        }, new[] { aug, sep });
        task.Status.ShouldBe(BulkImportStatus.WaitingForJobs);

        task.BeginRecalculation(DateTime.UtcNow, waitTimedOut: false);
        task.PendingPeriods().Select(p => p.Id).ShouldBe(new[] { sep });
        task.CompleteIfSettled();
        task.Status.ShouldBe(BulkImportStatus.Recalculating);

        task.RecordRun(sep, Guid.NewGuid());
        task.CompleteIfSettled();
        task.Status.ShouldBe(BulkImportStatus.Completed);
    }

    private static PlannedPeriod Period(string code, BulkImportPeriodSkip? skip = null)
    {
        var from = DateOnly.ParseExact(code + "-01", "yyyy-MM-dd");
        return new PlannedPeriod(code, from, from.AddMonths(1).AddDays(-1), skip);
    }

    private static BulkImportTask Finished(BulkImportTask task, params PlannedPeriod[] periods)
    {
        task.CompleteItem(task.Items.Single().Id);
        task.FinishImports(DateTime.UtcNow, periods, periods.Select(_ => Guid.NewGuid()).ToList());
        return task;
    }

    [Fact]
    public void Only_Selected_Periods_Wait_For_A_Run_And_The_Rest_Are_Not_Selected()
    {
        var task = Finished(Imported("2026-09"), Period("2026-08"), Period("2026-09"));

        task.Status.ShouldBe(BulkImportStatus.WaitingForJobs);
        task.Periods.Single(p => p.PeriodCode == "2026-08").Skip.ShouldBe(BulkImportPeriodSkip.NotSelected);
        task.PendingPeriods().Select(p => p.PeriodCode).ShouldBe(new[] { "2026-09" });
    }

    [Fact]
    public void Selected_Periods_That_Are_Closed_Or_Not_Started_Keep_Their_Own_Reason()
    {
        var task = Finished(Imported("2026-08", "2026-10"),
            Period("2026-08", BulkImportPeriodSkip.Closed), Period("2026-10", BulkImportPeriodSkip.NotStarted));

        task.Status.ShouldBe(BulkImportStatus.Completed);
        task.Periods.Select(p => p.Skip).ShouldBe(new BulkImportPeriodSkip?[] { BulkImportPeriodSkip.Closed, BulkImportPeriodSkip.NotStarted });
    }

    [Fact]
    public void A_Selected_Period_The_Batch_Does_Not_Touch_Is_Ignored()
    {
        var task = Finished(Imported("2026-07", "2026-09"), Period("2026-09"));

        task.Periods.Select(p => p.PeriodCode).ShouldBe(new[] { "2026-09" });
        task.PendingPeriods().Single().PeriodCode.ShouldBe("2026-09");
    }

    [Fact]
    public void Nothing_Selected_Completes_Right_After_The_Imports()
    {
        var task = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, Sep, Array.Empty<string>(), startImmediately: false);
        var fileId = Guid.NewGuid();
        task.AddFile(fileId, "f.xlsx", "h", 10, "blob");
        task.Recognize(fileId, Recognized(ImportKind.Punch), new[] { Guid.NewGuid() });
        task.AssignExecutionOrder();
        task.CompletePreview(Array.Empty<BulkImportBlocker>());
        task.Start(Array.Empty<BulkImportBlocker>());
        var punch = task.NextItem()!; task.BeginItem(punch.Id, Guid.NewGuid());

        Finished(task, Period("2026-09"));

        task.Status.ShouldBe(BulkImportStatus.Completed);
        task.Periods.Single().Skip.ShouldBe(BulkImportPeriodSkip.NotSelected);
        task.StopReason.ShouldBeNull();
    }

    [Fact]
    public void Selected_Periods_Are_Sorted_And_Deduplicated()
    {
        var task = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, Sep, new[] { "2026-09", "2026-07", "2026-09" }, startImmediately: false);

        task.RecalculatePeriods.ShouldBe(new[] { "2026-07", "2026-09" });
    }

    [Theory]
    [InlineData("2026-9")]
    [InlineData("2026-13")]
    [InlineData("202609")]
    [InlineData("")]
    [InlineData(null)]
    public void A_Malformed_Period_Code_Is_Rejected(string? code)
    {
        Should.Throw<BusinessException>(() => new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, Sep, new[] { code! }, startImmediately: false))
            .Code.ShouldBe(AttendanceErrorCodes.BulkImportInvalidPeriod);
    }

    [Fact]
    public void More_Than_The_Limit_Of_Periods_Is_Rejected()
    {
        var codes = Enumerable.Range(0, AttendanceConsts.MaxBulkImportRecalculatePeriods + 1).Select(i => new DateOnly(2024, 1, 1).AddMonths(i).ToString("yyyy-MM"));

        Should.Throw<BusinessException>(() => new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, Sep, codes, startImmediately: false))
            .Code.ShouldBe(AttendanceErrorCodes.BulkImportInvalidPeriod);
    }

    [Fact]
    public void Changing_Only_The_Selection_Does_Not_Rerun_The_Preview()
    {
        var (task, _) = Build(Sep, Recognized(ImportKind.Punch));
        task.CompletePreview(Array.Empty<BulkImportBlocker>());

        task.ChangeOptions(Sep, new[] { "2026-08", "2026-09" }).ShouldBeFalse();

        task.Status.ShouldBe(BulkImportStatus.AwaitingConfirmation);
        task.RecalculatePeriods.ShouldBe(new[] { "2026-08", "2026-09" });
    }
}
