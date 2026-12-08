using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import.Formats;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class BulkImportTaskRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IBulkImportTaskRepository _tasks;

    public BulkImportTaskRepository_Tests() => _tasks = GetRequiredService<IBulkImportTaskRepository>();

    [Fact]
    public async Task A_Task_Round_Trips_With_Children_And_Child_Changes_Persist_Across_Units_Of_Work()
    {
        var task = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, new DateOnly(2026, 9, 1), Array.Empty<string>(), false);
        var fileId = Guid.NewGuid(); var itemId = Guid.NewGuid();
        task.AddFile(fileId, "请假.xlsx", "abc", 10, "blob");
        task.Recognize(fileId, new FileClassification(FileRecognition.Recognized, new[] { new RecognizedPart(ImportKind.Leave, "假勤管理-请假", Array.Empty<string>(), null) },
            new[] { "假勤管理-请假" }, Array.Empty<string>(), null), new[] { itemId });
        task.AddIssue(Guid.NewGuid(), itemId, BulkImportIssueKind.UnmappedLeaveType, null, null, null, "调休假", 14);
        await WithUnitOfWorkAsync(() => _tasks.InsertAsync(task));

        await WithUnitOfWorkAsync(async () =>
        {
            var loaded = (await _tasks.FindActiveAsync())!;
            loaded.AssignExecutionOrder();
            loaded.CompletePreview(Array.Empty<BulkImportBlocker>());
            await _tasks.UpdateAsync(loaded);
        });

        var again = await WithUnitOfWorkAsync(() => _tasks.GetAsync(task.Id));
        again.Status.ShouldBe(BulkImportStatus.AwaitingConfirmation);
        again.Items.Single().ExecutionOrder.ShouldBe(1);
        again.Issues.Single().Count.ShouldBe(14);
        again.Files.Single().Recognition.ShouldBe(FileRecognition.Recognized);
    }

    [Fact]
    public async Task Find_Active_Ignores_Finished_Tasks()
    {
        var done = new BulkImportTask(Guid.NewGuid(), null, BulkImportSource.Ui, null, Array.Empty<string>(), false);
        done.Discard();
        await WithUnitOfWorkAsync(() => _tasks.InsertAsync(done));

        (await WithUnitOfWorkAsync(() => _tasks.FindActiveAsync())).ShouldBeNull();
    }
}
