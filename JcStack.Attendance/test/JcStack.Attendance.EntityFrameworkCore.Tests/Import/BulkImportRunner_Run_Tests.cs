using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.OvertimeMachine;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MiniExcelLibs;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Timing;
using Xunit;

namespace JcStack.Attendance.Import;

public class BulkImportRunner_Run_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IScheduleRegenerationQueue _queue = Substitute.For<IScheduleRegenerationQueue>();
    private static readonly string[] Aug = { "2026-08" };

    public BulkImportRunner_Run_Tests()
    {
        GetRequiredService<ImportFailureInjection>().Reset();
    }

    // fixture 数据在 2026-08；测试默认时钟是 2026-01-15，8 月会被当成「尚未开始」，这里把今天挪到 10 月初
    protected override void AfterAddApplication(IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton<IClock>(new FixedTestClock(new DateTime(2026, 10, 3, 0, 0, 0, DateTimeKind.Utc))));
        services.Replace(ServiceDescriptor.Singleton(_queue));
        services.Configure<AttendanceBulkImportOptions>(o => { o.PollDelay = TimeSpan.FromSeconds(1); o.MaxWait = TimeSpan.FromHours(1); });
    }

    private IBulkImportTaskRepository Tasks => GetRequiredService<IBulkImportTaskRepository>();
    private IImportBatchRepository Batches => GetRequiredService<IImportBatchRepository>();

    /// <summary>反复执行推进作业直到它不再给自己排下一步；作业里排出的其他作业（重算批次、对账）只捕获不执行。</summary>
    private async Task<BulkImportTask> RunAsync(Guid taskId, int maxSteps = 40)
    {
        for (var i = 0; i < maxSteps; i++)
        {
            List<object> captured;
            using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            {
                await GetRequiredService<AdvanceBulkImportJob>().ExecuteAsync(new AdvanceBulkImportArgs(null, taskId));
                captured = capture.Captured.ToList();
            }
            if (!captured.OfType<AdvanceBulkImportArgs>().Any()) break;
        }
        return await WithUnitOfWorkAsync(() => Tasks.GetAsync(taskId));
    }

    private Task<Guid> PreparedAsync(IReadOnlyList<string> periods, params string[] fixtures) => PreparedAsync(new DateOnly(2026, 8, 1), periods, fixtures);

    private Task<Guid> PreparedAsync(DateOnly month, IReadOnlyList<string> periods, params string[] fixtures)
        => PreparedAsync(month, periods, fixtures.Select(f => new BulkImportUpload(f, File.ReadAllBytes(FixturePaths.WeCom(f)))).ToList());

    private async Task<Guid> PreparedAsync(DateOnly month, IReadOnlyList<string> periods, IReadOnlyList<BulkImportUpload> uploads)
    {
        var manager = GetRequiredService<BulkImportManager>();
        Guid id;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            id = (await WithUnitOfWorkAsync(() => manager.CreateAsync(BulkImportSource.Ui, uploads, month, periods, false))).Id;
        await RunAsync(id);   // 预览到待确认
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            await WithUnitOfWorkAsync(async () => await manager.StartAsync(await Tasks.GetAsync(id)));
        return id;
    }

    [Fact]
    public async Task Imports_In_Order_Then_Starts_One_Run_Per_Affected_Period_And_Deletes_The_Files()
    {
        var id = await PreparedAsync(Aug, "leave.xlsx", "punch.xlsx", "hr-roster.xlsx");

        var task = await RunAsync(id);

        task.Status.ShouldBe(BulkImportStatus.Completed);
        task.Items.ShouldAllBe(i => i.Outcome == BulkImportItemOutcome.Imported);
        var batches = await WithUnitOfWorkAsync(() => Batches.GetListByIdsAsync(task.Items.Select(i => i.BatchId!.Value).ToList()));
        batches.OrderBy(b => b.CreationTime).Select(b => b.Kind).ShouldBe(new[] { ImportKind.HrRoster, ImportKind.Punch, ImportKind.Leave });
        task.Periods.Single(p => p.PeriodCode == "2026-08").RunId.ShouldNotBeNull();
        foreach (var file in task.Files.Where(f => f.BlobName != null))
            (await GetRequiredService<IBlobContainer<BulkImportFileContainer>>().ExistsAsync(file.BlobName!)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_Failed_Roster_Stops_Everything()
    {
        GetRequiredService<ImportFailureInjection>().FailKind = ImportKind.HrRoster;
        var id = await PreparedAsync(Aug, "punch.xlsx", "hr-roster.xlsx");

        var task = await RunAsync(id);

        task.Status.ShouldBe(BulkImportStatus.Stopped);
        task.Items.Single(i => i.Kind == ImportKind.Punch).Outcome.ShouldBe(BulkImportItemOutcome.NotRunStopped);
        task.Periods.ShouldBeEmpty();
        foreach (var file in task.Files.Where(f => f.BlobName != null))
            (await GetRequiredService<IBlobContainer<BulkImportFileContainer>>().ExistsAsync(file.BlobName!)).ShouldBeFalse();
    }

    [Fact]
    public async Task Another_File_Failing_Imports_The_Rest_But_Skips_Recalculation()
    {
        GetRequiredService<ImportFailureInjection>().FailKind = ImportKind.Leave;
        var id = await PreparedAsync(Aug, "punch.xlsx", "leave.xlsx", "hr-roster.xlsx");

        var task = await RunAsync(id);

        task.Status.ShouldBe(BulkImportStatus.Completed);
        task.Items.Single(i => i.Kind == ImportKind.Punch).Outcome.ShouldBe(BulkImportItemOutcome.Imported);
        task.Periods.ShouldNotBeEmpty();
        task.Periods.ShouldAllBe(p => p.RunId == null && p.Skip == BulkImportPeriodSkip.FileFailed);
        task.StopReason.ShouldNotBeNull();
    }

    [Fact]
    public async Task Only_The_Selected_Period_Among_Several_Touched_Gets_A_Run()
    {
        // 花名册月份取 9 月，请假与打卡在 8 月：本批涉及 8、9 两期，只勾 8 月
        var id = await PreparedAsync(new DateOnly(2026, 9, 1), Aug, "leave.xlsx", "punch.xlsx", "hr-roster.xlsx");

        var task = await RunAsync(id);

        task.Status.ShouldBe(BulkImportStatus.Completed);
        task.Items.ShouldAllBe(i => i.Outcome == BulkImportItemOutcome.Imported);
        task.Periods.Single(p => p.PeriodCode == "2026-08").RunId.ShouldNotBeNull();
        var unselected = task.Periods.Single(p => p.PeriodCode == "2026-09");
        unselected.RunId.ShouldBeNull();
        unselected.Skip.ShouldBe(BulkImportPeriodSkip.NotSelected);
    }

    [Fact]
    public async Task A_Crash_While_Starting_A_Run_Records_It_As_Not_Started_Instead_Of_Retrying_Forever()
    {
        var id = await PreparedAsync(Aug, "punch.xlsx", "hr-roster.xlsx");
        GetRequiredService<ISettlementLock>().TryAcquireAsync(Arg.Any<CancellationToken>()).Returns<bool>(_ => throw new InvalidOperationException("boom"));

        var task = await RunAsync(id);

        task.Status.ShouldBe(BulkImportStatus.Completed);
        var aug = task.Periods.Single(p => p.PeriodCode == "2026-08");
        aug.Skip.ShouldBe(BulkImportPeriodSkip.StartFailed);
        aug.ErrorCode.ShouldBe(BulkImportRunner.SystemErrorCode);
    }

    [Fact]
    public async Task A_Task_Waiting_To_Recalculate_Can_Be_Discarded_And_Its_Files_Are_Deleted()
    {
        var aug = (From: new DateOnly(2026, 8, 1), To: new DateOnly(2026, 8, 31));
        // 一条在跑的 Run 让任务停在核算中
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(aug.From, aug.To, new[] { Guid.NewGuid() }));
        var id = await PreparedAsync(Aug, "punch.xlsx", "hr-roster.xlsx");
        (await RunAsync(id, maxSteps: 8)).Status.ShouldBe(BulkImportStatus.Recalculating);

        var manager = GetRequiredService<BulkImportManager>();
        await WithUnitOfWorkAsync(async () =>
        {
            var task = await Tasks.GetAsync(id);
            await manager.DiscardAsync(task);
            await Tasks.UpdateAsync(task);
        });

        var discarded = await RunAsync(id);
        discarded.Status.ShouldBe(BulkImportStatus.Discarded);
        discarded.Periods.Single(p => p.PeriodCode == "2026-08").RunId.ShouldBeNull();
        foreach (var file in discarded.Files.Where(f => f.BlobName != null))
            (await GetRequiredService<IBlobContainer<BulkImportFileContainer>>().ExistsAsync(file.BlobName!)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_Pickup_That_Misses_The_Lock_Comes_Back_Later_Instead_Of_Dropping_The_Chain()
    {
        var id = await PreparedAsync(Array.Empty<string>(), "punch.xlsx", "hr-roster.xlsx");

        List<object> captured;
        await using (await GetRequiredService<IAbpDistributedLock>().TryAcquireAsync($"Attendance:BulkImport:{id:N}"))
        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await GetRequiredService<AdvanceBulkImportJob>().ExecuteAsync(new AdvanceBulkImportArgs(null, id));
            captured = capture.Captured.ToList();
        }

        captured.OfType<AdvanceBulkImportArgs>().ShouldHaveSingleItem().TaskId.ShouldBe(id);
        (await WithUnitOfWorkAsync(() => Tasks.GetAsync(id))).Items.ShouldAllBe(i => i.Outcome == BulkImportItemOutcome.Pending);
    }

    [Fact]
    public async Task Pending_Follow_Up_Jobs_Hold_The_Recalculation()
    {
        _queue.HasPendingAssignmentFollowUpAsync().Returns(true);
        var id = await PreparedAsync(Aug, "punch.xlsx", "hr-roster.xlsx");

        (await RunAsync(id, maxSteps: 8)).Status.ShouldBe(BulkImportStatus.WaitingForJobs);

        _queue.HasPendingAssignmentFollowUpAsync().Returns(false);
        (await RunAsync(id)).Status.ShouldBe(BulkImportStatus.Completed);
    }

    [Fact]
    public async Task An_Overlapping_Partial_Run_Is_Never_Adopted_The_Task_Starts_Its_Own_Whole_Period_Run()
    {
        var aug = (From: new DateOnly(2026, 8, 1), To: new DateOnly(2026, 8, 31));
        var partialEmployee = Guid.NewGuid();
        Guid partial;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            partial = (await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(aug.From, aug.To, new[] { partialEmployee }))).Id;
        var id = await PreparedAsync(Aug, "punch.xlsx", "hr-roster.xlsx");

        // 有 Run 在跑时本期一直挂起，不采用它
        var waiting = await RunAsync(id, maxSteps: 8);
        waiting.Status.ShouldBe(BulkImportStatus.Recalculating);
        waiting.Periods.Single(p => p.PeriodCode == "2026-08").RunId.ShouldBeNull();

        // 导完之后别人又另起一条只算部分员工的：同样不采用
        await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().TryAbandonAsync(partial, "test", DateTime.UtcNow));
        Guid laterPartial;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            laterPartial = (await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(aug.From, aug.To, new[] { partialEmployee }))).Id;
        var stillWaiting = await RunAsync(id, maxSteps: 8);
        stillWaiting.Status.ShouldBe(BulkImportStatus.Recalculating);
        stillWaiting.Periods.Single(p => p.PeriodCode == "2026-08").RunId.ShouldBeNull();

        // 它结束（这里用放弃代替）后，下一轮自己发起一条整期全员的 Run
        await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().TryAbandonAsync(laterPartial, "test", DateTime.UtcNow));
        var task = await RunAsync(id);

        task.Status.ShouldBe(BulkImportStatus.Completed);
        var runId = task.Periods.Single(p => p.PeriodCode == "2026-08").RunId;
        runId.ShouldNotBeNull();
        runId.ShouldNotBe(partial);
        runId.ShouldNotBe(laterPartial);
        var run = await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().GetAsync(runId.Value));
        run.DateFrom.ShouldBe(aug.From);
        run.DateTo.ShouldBe(aug.To);
        run.EmployeeIds.ShouldNotBeEmpty();
        run.EmployeeIds.ShouldNotBe(new List<Guid> { partialEmployee });
    }

    [Fact]
    public async Task A_Batch_Already_Created_By_An_Earlier_Attempt_Is_Not_Imported_Again()
    {
        var id = await PreparedAsync(Array.Empty<string>(), "punch.xlsx", "hr-roster.xlsx");
        // 模拟上一次执行：花名册项已记下批次 Id，批次也已落库，但任务还没来得及记「完成」
        var batchId = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            var task = await Tasks.GetAsync(id);
            task.BeginItem(task.NextItem()!.Id, batchId);
            await Tasks.UpdateAsync(task);
        });
        await GetRequiredService<ImportFailureRecorder>().RecordAsync(ImportKind.HrRoster, "hr-roster.xlsx", false, "上一次执行留下的", batchId);

        var result = await RunAsync(id);

        (await WithUnitOfWorkAsync(() => Batches.GetCountAsync(ImportKind.HrRoster, null))).ShouldBe(2);   // 试运行 1 + 上一次 1，没有第 3 条
        result.Items.Single(i => i.Kind == ImportKind.HrRoster).BatchId.ShouldBe(batchId);
        result.Status.ShouldBe(BulkImportStatus.Stopped);   // 上一次那条是失败批次，按失败处理
    }

    /// <summary>8 月的文员表：一个人 1 号记 8 小时。</summary>
    private static BulkImportUpload ClerkSheet()
    {
        var header = new object[] { "NO.", "姓名", "日期" }.Concat(Enumerable.Range(1, 31).Select(d => (object)d.ToString())).ToArray();
        var rows = new List<object[]> { new object[] { "2026年8月考勤统计表" }, header, new object[] { "", "", "星期", "六" }, new object[] { "1", "张三", "正班时长", "8" } };
        var width = rows.Max(r => r.Length);
        using var stream = new MemoryStream();
        MiniExcel.SaveAs(stream, rows.Select(r => Enumerable.Range(0, width).ToDictionary(i => $"c{i}", i => i < r.Length ? r[i] : "")).ToList(), printHeader: false, sheetName: "8月");
        return new BulkImportUpload("文员表.xlsx", stream.ToArray());
    }

    /// <summary>11 月的弹性时长卡（另存为 xlsx）。</summary>
    private static BulkImportUpload FlexibleHoursCards()
        => new("弹性时长.xlsx", OvertimeMachineImport_Tests.Workbook(new OvertimeMachineImport_Tests.Person("9001", "张三", (3, "20:30\n22:00"))).ToArray());

    private Task SeedPeriodAsync(string code, DateOnly from, DateOnly to)
        => WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(new AttendancePeriod(Guid.NewGuid(), null, code, from, to), autoSave: true));

    [Fact]
    public async Task Clerk_Sheets_And_Flexible_Hours_Cards_Are_Imported_But_Only_Punch_Data_Plans_Recalculation()
    {
        await SeedPeriodAsync("2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        var uploads = new[] { "punch.xlsx", "hr-roster.xlsx" }.Select(f => new BulkImportUpload(f, File.ReadAllBytes(FixturePaths.WeCom(f))))
            .Append(FlexibleHoursCards()).Append(ClerkSheet()).ToList();
        var id = await PreparedAsync(new DateOnly(2026, 8, 1), Aug, uploads);

        var task = await RunAsync(id);

        task.Status.ShouldBe(BulkImportStatus.Completed);
        task.Items.Select(i => i.Kind).ShouldBe(new[] { ImportKind.Punch, ImportKind.HrRoster, ImportKind.OvertimeMachine, ImportKind.FrontlineSheet }, ignoreOrder: true);
        task.Items.ShouldAllBe(i => i.Outcome == BulkImportItemOutcome.Imported);
        (await WithUnitOfWorkAsync(() => GetRequiredService<IOvertimeMachinePunchRepository>().GetCountAsync())).ShouldBe(2);
        var snapshots = await WithUnitOfWorkAsync(() => GetRequiredService<IReconcileSnapshotRepository>().GetListAsync("2026-08", ReconcileSnapshotKind.FrontlineSheets));
        snapshots.ShouldHaveSingleItem().ImportBatchId.ShouldBe(task.Items.Single(i => i.Kind == ImportKind.FrontlineSheet).BatchId);
        // 11 月的弹性时长卡与文员表都不计入要重算的周期
        task.Periods.Select(p => p.PeriodCode).ShouldBe(new[] { "2026-08" });
    }

    [Fact]
    public async Task A_Batch_Of_Only_Flexible_Hours_Cards_Plans_No_Recalculation()
    {
        // 以前导过花名册，本批不带花名册也能开始
        var roster = GetRequiredService<ImportBatchManager>().Create(ImportKind.HrRoster, "hr-roster.xlsx", dryRun: false)
            .Complete(1, 1, 0, 0, 0, 0, new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        await WithUnitOfWorkAsync(() => Batches.InsertAsync(roster, autoSave: true));
        var id = await PreparedAsync(new DateOnly(2026, 11, 1), Array.Empty<string>(), new[] { FlexibleHoursCards() });

        var task = await RunAsync(id);

        task.Status.ShouldBe(BulkImportStatus.Completed);
        task.Items.ShouldHaveSingleItem().Outcome.ShouldBe(BulkImportItemOutcome.Imported);
        (await WithUnitOfWorkAsync(() => GetRequiredService<IOvertimeMachinePunchRepository>().GetCountAsync())).ShouldBe(2);
        task.Periods.ShouldBeEmpty();
    }
}
