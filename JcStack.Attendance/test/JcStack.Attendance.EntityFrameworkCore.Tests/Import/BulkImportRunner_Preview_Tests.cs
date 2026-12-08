using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Schedule;
using MiniExcelLibs;
using Shouldly;
using Volo.Abp.Localization;
using Volo.Abp.SettingManagement;
using Xunit;

namespace JcStack.Attendance.Import;

public class BulkImportRunner_Preview_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly BulkImportRunner _runner;
    private readonly BulkImportManager _manager;
    private readonly IBulkImportTaskRepository _tasks;
    private readonly IImportBatchRepository _batches;
    private readonly ImportFailureInjection _injection;

    public BulkImportRunner_Preview_Tests()
    {
        _runner = GetRequiredService<BulkImportRunner>();
        _manager = GetRequiredService<BulkImportManager>();
        _tasks = GetRequiredService<IBulkImportTaskRepository>();
        _batches = GetRequiredService<IImportBatchRepository>();
        _injection = GetRequiredService<ImportFailureInjection>();
        _injection.Reset();
    }

    private async Task<BulkImportTask> PreviewAsync(DateOnly? month, params string[] fixtures)
    {
        BulkImportTask task;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            task = await WithUnitOfWorkAsync(() => _manager.CreateAsync(BulkImportSource.Ui,
                fixtures.Select(f => new BulkImportUpload(f, File.ReadAllBytes(FixturePaths.WeCom(f)))).ToList(), month, Array.Empty<string>(), false));
            (await _runner.AdvanceAsync(task.Id)).ShouldBeNull();
        }
        return await WithUnitOfWorkAsync(() => _tasks.GetAsync(task.Id));
    }

    private static async Task<byte[]> ScheduleTableAsync(params (string Account, string From, string To, string Group)[] rows)
    {
        using var stream = new MemoryStream();
        var sheet = rows.Select(r => new Dictionary<string, object?>
        {
            [ScheduleTemplateFormat.ColAccount] = r.Account, [ScheduleTemplateFormat.ColName] = r.Account,
            [ScheduleTemplateFormat.ColFrom] = r.From, [ScheduleTemplateFormat.ColTo] = r.To,
            [ScheduleTemplateFormat.ColGroup] = r.Group, [ScheduleTemplateFormat.ColShift] = null, [ScheduleTemplateFormat.ColRemark] = null
        }).ToList();
        await MiniExcel.SaveAsAsync(stream, sheet, sheetName: ScheduleTemplateFormat.Sheet);
        return stream.ToArray();
    }

    private async Task<BulkImportTask> PreviewUploadsAsync(DateOnly? month, params BulkImportUpload[] uploads)
    {
        BulkImportTask task;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            task = await WithUnitOfWorkAsync(() => _manager.CreateAsync(BulkImportSource.Ui, uploads.ToList(), month, Array.Empty<string>(), false));
            (await _runner.AdvanceAsync(task.Id)).ShouldBeNull();
        }
        return await WithUnitOfWorkAsync(() => _tasks.GetAsync(task.Id));
    }

    private async Task MarkRosterImportedAsync()
    {
        var manager = GetRequiredService<ImportBatchManager>();
        var batch = manager.Create(ImportKind.HrRoster, "hr-roster.xlsx", false);
        manager.Record(batch, Array.Empty<ImportOutcome>(), new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        await WithUnitOfWorkAsync(() => _batches.InsertAsync(batch, autoSave: true));
    }

    /// <summary>排班表与已有分配冲突、账号未建档的行要到正式导入才失败；预览时先试运行，让 HR 事先看到会失败几行。</summary>
    [Fact]
    public async Task A_Schedule_Table_Is_Dry_Run_In_Preview_And_Writes_Nothing()
    {
        await MarkRosterImportedAsync();
        var file = await ScheduleTableAsync(("ghost-account", "2026-08-03", "2026-08-05", "不存在的组"));
        var assignments = GetRequiredService<IEmployeeAssignmentRepository>();
        var before = await WithUnitOfWorkAsync(() => assignments.GetCountAsync(null, null, null, null, null));

        var task = await PreviewUploadsAsync(new DateOnly(2026, 8, 1), new BulkImportUpload("schedule.xlsx", file));

        var item = task.Items.Single(i => i.Kind == ImportKind.Schedule);
        item.RosterPreviewFailure.ShouldBeNull();
        var trial = await WithUnitOfWorkAsync(() => _batches.GetAsync(item.PreviewBatchId!.Value));
        trial.DryRun.ShouldBeTrue();
        trial.Failed.ShouldBe(1);
        (await WithUnitOfWorkAsync(() => assignments.GetCountAsync(null, null, null, null, null))).ShouldBe(before);
        task.Status.ShouldBe(BulkImportStatus.AwaitingConfirmation);
    }

    [Fact]
    public async Task A_Failing_Schedule_Trial_Is_Recorded_But_Does_Not_Block_Like_A_Roster()
    {
        await MarkRosterImportedAsync();
        _injection.FailKind = ImportKind.Schedule;
        _injection.FailDryRun = true;
        var file = await ScheduleTableAsync(("zhangsan", "2026-08-03", "2026-08-05", "任意组"));

        var task = await PreviewUploadsAsync(new DateOnly(2026, 8, 1), new BulkImportUpload("schedule.xlsx", file));

        task.Items.Single(i => i.Kind == ImportKind.Schedule).RosterPreviewFailure.ShouldNotBeNull();
        task.Status.ShouldBe(BulkImportStatus.AwaitingConfirmation);
        task.GetBlockers(rosterEverImported: true).ShouldBeEmpty();
    }

    [Fact]
    public async Task Preview_Recognizes_Parses_Orders_Lists_Issues_And_Dry_Runs_The_Roster_Only()
    {
        var task = await PreviewAsync(new DateOnly(2026, 8, 1), "leave.xlsx", "punch.xlsx", "hr-roster.xlsx");

        task.Status.ShouldBe(BulkImportStatus.AwaitingConfirmation);
        task.Items.OrderBy(i => i.ExecutionOrder).Select(i => i.Kind).ShouldBe(new[] { ImportKind.HrRoster, ImportKind.Punch, ImportKind.Leave });
        var punch = task.Items.Single(i => i.Kind == ImportKind.Punch);
        punch.TotalRows.ShouldBe(22);
        punch.DataFrom.ShouldBe(new DateOnly(2026, 8, 3));
        punch.DominantMonth.ShouldBe(new DateOnly(2026, 8, 1));

        var leave = task.Items.Single(i => i.Kind == ImportKind.Leave);
        task.Issues.ShouldContain(i => i.ItemId == leave.Id && i.Kind == BulkImportIssueKind.UnmappedLeaveType);
        leave.ParseErrorCount.ShouldBeGreaterThan(0);
        task.Issues.Count(i => i.ItemId == leave.Id && i.Kind == BulkImportIssueKind.ParseError).ShouldBe(leave.ParseErrorCount);

        var roster = task.Items.Single(i => i.Kind == ImportKind.HrRoster);
        var dryRun = await WithUnitOfWorkAsync(() => _batches.GetAsync(roster.PreviewBatchId!.Value));
        dryRun.DryRun.ShouldBeTrue();
        (await WithUnitOfWorkAsync(() => _batches.GetCountAsync(null, null))).ShouldBe(1);   // 打卡与请假没有试运行批次
    }

    [Fact]
    public async Task A_Roster_Without_A_Month_Is_Not_Dry_Run_And_Blocks_Until_The_Month_Is_Filled_In()
    {
        var created = await CreateAsync(null, "hr-roster.xlsx");
        await _runner.AdvanceAsync(created.Id);
        var task = await WithUnitOfWorkAsync(() => _tasks.GetAsync(created.Id));
        task.Items.Single().PreviewBatchId.ShouldBeNull();
        (await WithUnitOfWorkAsync(() => _manager.GetBlockersAsync(task))).ShouldContain(BulkImportBlocker.MonthMissing);

        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var loaded = await _tasks.GetAsync(created.Id);
                await _manager.ChangeOptionsAsync(loaded, new DateOnly(2026, 8, 1), Array.Empty<string>());
                await _tasks.UpdateAsync(loaded);
            });
            await _runner.AdvanceAsync(created.Id);
        }

        var periods = await WithUnitOfWorkAsync(async () => await _manager.EstimatePeriodsAsync(await _tasks.GetAsync(created.Id)));
        periods.Select(p => p.Code).ShouldBe(new[] { "2026-08" });
    }

    private async Task<BulkImportTask> CreateAsync(DateOnly? month, params string[] fixtures)
    {
        using var _ = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        return await WithUnitOfWorkAsync(() => _manager.CreateAsync(BulkImportSource.Ui,
            fixtures.Select(f => new BulkImportUpload(f, File.ReadAllBytes(FixturePaths.WeCom(f)))).ToList(), month, Array.Empty<string>(), false));
    }

    [Fact]
    public async Task Previewing_Again_After_A_Month_Change_Reruns_Only_The_Roster_Dry_Run()
    {
        var created = await CreateAsync(new DateOnly(2026, 8, 1), "leave.xlsx", "hr-roster.xlsx");
        await _runner.AdvanceAsync(created.Id);
        var first = await WithUnitOfWorkAsync(() => _tasks.GetAsync(created.Id));
        var firstItemIds = first.Items.Select(i => i.Id).OrderBy(x => x).ToList();
        var firstIssueIds = first.Issues.Select(i => i.Id).OrderBy(x => x).ToList();
        var firstBatchId = first.Items.Single(i => i.Kind == ImportKind.HrRoster).PreviewBatchId;
        firstIssueIds.ShouldNotBeEmpty();

        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var task = await _tasks.GetAsync(created.Id);
                await _manager.ChangeOptionsAsync(task, new DateOnly(2026, 9, 1), Array.Empty<string>());
                await _tasks.UpdateAsync(task);
            });
            (await _runner.AdvanceAsync(created.Id)).ShouldBeNull();
        }

        var second = await WithUnitOfWorkAsync(() => _tasks.GetAsync(created.Id));
        second.Status.ShouldBe(BulkImportStatus.AwaitingConfirmation);
        second.Items.Select(i => i.Id).OrderBy(x => x).ShouldBe(firstItemIds);
        second.Issues.Select(i => i.Id).OrderBy(x => x).ShouldBe(firstIssueIds);
        var secondBatchId = second.Items.Single(i => i.Kind == ImportKind.HrRoster).PreviewBatchId;
        secondBatchId.ShouldNotBeNull();
        secondBatchId.ShouldNotBe(firstBatchId);
        (await WithUnitOfWorkAsync(() => _batches.GetCountAsync(null, null))).ShouldBe(2);
    }

    [Fact]
    public async Task A_Failing_Roster_Dry_Run_Keeps_The_Parse_Results_And_Blocks()
    {
        // 与宿主 appsettings 一致；后台作业线程上没有请求文化，这里用英文模拟，失败原因仍按默认语言给出
        await GetRequiredService<ISettingManager>().SetGlobalAsync(LocalizationSettingNames.DefaultLanguage, "zh-Hans");
        _injection.FailKind = ImportKind.HrRoster;
        _injection.FailDryRun = true;

        BulkImportTask task;
        using (CultureHelper.Use("en")) task = await PreviewAsync(new DateOnly(2026, 8, 1), "leave.xlsx", "hr-roster.xlsx");

        task.Status.ShouldBe(BulkImportStatus.AwaitingConfirmation);
        task.Files.ShouldAllBe(f => f.Recognition != null);
        task.Items.ShouldAllBe(i => i.Previewed && i.PreviewFailure == null);
        task.Items.Single(i => i.Kind == ImportKind.Leave).TotalRows.ShouldBeGreaterThan(0);
        var roster = task.Items.Single(i => i.Kind == ImportKind.HrRoster);
        roster.PreviewBatchId.ShouldBeNull();
        roster.RosterPreviewFailure.ShouldBe($"导入文件格式无效：{FailingImportPipeline.BusinessReason}");
        (await WithUnitOfWorkAsync(() => _manager.GetBlockersAsync(task))).ShouldContain(BulkImportBlocker.RosterPreviewFailed);
    }

    [Fact]
    public async Task A_Parser_Crash_Fails_Only_That_Item_And_The_Preview_Still_Completes()
    {
        _injection.ParseThrowKind = ImportKind.Leave;

        var task = await PreviewAsync(new DateOnly(2026, 8, 1), "leave.xlsx", "punch.xlsx");

        task.Status.ShouldBe(BulkImportStatus.AwaitingConfirmation);
        var leave = task.Items.Single(i => i.Kind == ImportKind.Leave);
        leave.PreviewFailure.ShouldBe("导入时发生系统错误，详见服务器日志");
        task.Issues.ShouldNotContain(i => i.ItemId == leave.Id);
        task.Items.Single(i => i.Kind == ImportKind.Punch).PreviewFailure.ShouldBeNull();
    }

    [Fact]
    public async Task A_Non_Business_Failure_Shows_A_Generic_Message_Without_The_Internal_Detail()
    {
        _injection.FailKind = ImportKind.HrRoster;
        _injection.FailDryRun = true;
        _injection.ThrowNonBusiness = true;

        var task = await PreviewAsync(new DateOnly(2026, 8, 1), "hr-roster.xlsx");

        var failure = task.Items.Single().RosterPreviewFailure.ShouldNotBeNull();
        failure.ShouldBe("导入时发生系统错误，详见服务器日志");
        failure.ShouldNotContain(FailingImportPipeline.NonBusinessMessage);
    }
}
