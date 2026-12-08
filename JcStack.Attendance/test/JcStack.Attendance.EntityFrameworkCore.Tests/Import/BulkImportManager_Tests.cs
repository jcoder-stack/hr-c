using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import.Formats;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.Content;
using Xunit;

namespace JcStack.Attendance.Import;

public class BulkImportManager_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly BulkImportManager _manager;
    private readonly IBulkImportTaskRepository _tasks;
    private readonly IBlobContainer<BulkImportFileContainer> _blobs;

    public BulkImportManager_Tests()
    {
        _manager = GetRequiredService<BulkImportManager>();
        _tasks = GetRequiredService<IBulkImportTaskRepository>();
        _blobs = GetRequiredService<IBlobContainer<BulkImportFileContainer>>();
    }

    private static BulkImportUpload Fixture(string name) => new(name, File.ReadAllBytes(FixturePaths.WeCom(name)));

    private Task<BulkImportTask> CreateAsync(params BulkImportUpload[] uploads)
        => WithUnitOfWorkAsync(() => _manager.CreateAsync(BulkImportSource.Ui, uploads, new DateOnly(2026, 8, 1), Array.Empty<string>(), false));

    [Fact]
    public async Task Files_Are_Stored_Duplicates_Are_Marked_And_Lock_Files_Are_Dropped()
    {
        var leave = Fixture("leave.xlsx");
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();

        var task = await CreateAsync(leave, new BulkImportUpload("~$leave.xlsx", new byte[] { 1 }), new BulkImportUpload("副本.xlsx", leave.Content), new BulkImportUpload("大.xlsx", null));

        task.Files.Select(f => f.FileName).ShouldBe(new[] { "leave.xlsx", "副本.xlsx", "大.xlsx" });
        task.Files.Single(f => f.FileName == "副本.xlsx").Recognition.ShouldBe(FileRecognition.Duplicate);
        task.Files.Single(f => f.FileName == "大.xlsx").Recognition.ShouldBe(FileRecognition.Unreadable);
        (await _blobs.GetAllBytesOrNullAsync(task.Files.Single(f => f.FileName == "leave.xlsx").BlobName!)).ShouldBe(leave.Content);
        capture.Captured.OfType<AdvanceBulkImportArgs>().Single().TaskId.ShouldBe(task.Id);
    }

    // 并发的另一个请求在我们等锁期间提交了任务：只有先拿锁再查，才会看到它而不是重复建一个
    [Fact]
    public async Task The_Active_Task_Check_Runs_After_The_Creation_Lock_Is_Held()
    {
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        var rival = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, null, Array.Empty<string>(), false);
        GetRequiredService<IBulkImportCreationLock>().AcquireAsync(Arg.Any<CancellationToken>())
            .Returns(_ => _tasks.InsertAsync(rival, autoSave: true));

        var ex = await Should.ThrowAsync<BusinessException>(() => CreateAsync(Fixture("leave.xlsx")));

        ex.Code.ShouldBe(AttendanceErrorCodes.BulkImportAlreadyActive);
        ex.Data["Id"].ShouldBe(rival.Id);
        await GetRequiredService<IBulkImportCreationLock>().Received(1).AcquireAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Too_Many_Files_Or_None_Are_Refused()
    {
        var many = Enumerable.Range(0, AttendanceConsts.MaxBulkImportFiles + 1).Select(i => new BulkImportUpload($"{i}.xlsx", new byte[] { (byte)i })).ToArray();
        (await Should.ThrowAsync<BusinessException>(() => CreateAsync(many))).Code.ShouldBe(AttendanceErrorCodes.BulkImportTooLarge);
        (await Should.ThrowAsync<BusinessException>(() => CreateAsync(new BulkImportUpload("~$x.xlsx", new byte[] { 1 })))).Code.ShouldBe(AttendanceErrorCodes.BulkImportNoFiles);
    }

    [Fact]
    public async Task Starting_Twice_Enqueues_One_Advance_And_Refuses_The_Second()
    {
        // 「导入过花名册」要成立，否则只有打卡项会被 RosterNeverImported 拦下：先真实导一份 HR 花名册
        await GetRequiredService<IImportAppService>().ImportAsync(new ImportFileInput
        {
            Kind = ImportKind.HrRoster, Month = new DateOnly(2026, 8, 1),
            File = new RemoteStreamContent(File.OpenRead(FixturePaths.WeCom("hr-roster.xlsx")), "hr-roster.xlsx")
        });
        var task = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, null, Array.Empty<string>(), false);
        var fileId = Guid.NewGuid();
        task.AddFile(fileId, "punch.xlsx", "h", 1, null);
        task.Recognize(fileId, new FileClassification(FileRecognition.Recognized,
            new[] { new RecognizedPart(ImportKind.Punch, "打卡详情", Array.Empty<string>(), null) }, new[] { "打卡详情" }, Array.Empty<string>(), null), new[] { Guid.NewGuid() });
        task.AssignExecutionOrder();
        task.CompletePreview(Array.Empty<BulkImportBlocker>());
        await WithUnitOfWorkAsync(() => _tasks.InsertAsync(task));

        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        await WithUnitOfWorkAsync(async () =>
        {
            var loaded = await _tasks.GetAsync(task.Id);
            await _manager.StartAsync(loaded);
            await _tasks.UpdateAsync(loaded);
        });
        var ex = await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(async () => await _manager.StartAsync(await _tasks.GetAsync(task.Id))));

        ex.Code.ShouldBe(AttendanceErrorCodes.BulkImportInvalidState);
        capture.Captured.OfType<AdvanceBulkImportArgs>().Count().ShouldBe(1);
    }

    [Fact]
    public async Task Discarding_Deletes_The_Stored_Content()
    {
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();
        var task = await CreateAsync(Fixture("leave.xlsx"));

        await WithUnitOfWorkAsync(async () => await _manager.DiscardAsync(await _tasks.GetAsync(task.Id)));

        (await _blobs.ExistsAsync(task.Files.Single().BlobName!)).ShouldBeFalse();
        (await WithUnitOfWorkAsync(() => _tasks.GetAsync(task.Id))).Status.ShouldBe(BulkImportStatus.Discarded);
    }
}
