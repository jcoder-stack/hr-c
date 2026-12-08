using System;
using System.Threading.Tasks;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class ImportBatchRepository_DetachedUpdate_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IImportBatchRepository _repository;

    public ImportBatchRepository_DetachedUpdate_Tests()
    {
        _repository = GetRequiredService<IImportBatchRepository>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_Detached_Batch_Saves_New_Children_And_Keeps_Unloaded_Ones(bool includeDetails)
    {
        var batchId = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            var batch = new ImportBatch(batchId, null, ImportKind.Punch, "punch.xlsx", dryRun: false)
                .AddRow(Guid.NewGuid(), 1, ImportRowOutcome.Warning, null, "acct", "提示")
                .Complete(1, 0, 0, 0, 0, 0, null, null);
            await _repository.InsertAsync(batch, autoSave: true);
        });

        var detached = await WithUnitOfWorkAsync(() => _repository.GetAsync(batchId, includeDetails));
        detached.MarkRolledBack();
        if (includeDetails) detached.AddSkip(Guid.NewGuid(), ImportSkipReason.Unspecified, 3);
        await WithUnitOfWorkAsync(() => _repository.UpdateAsync(detached));

        var reloaded = await WithUnitOfWorkAsync(() => _repository.GetAsync(batchId));
        reloaded.Status.ShouldBe(ImportBatchStatus.RolledBack);
        reloaded.Rows.ShouldHaveSingleItem().Message.ShouldBe("提示");
        reloaded.Skips.Count.ShouldBe(includeDetails ? 1 : 0);
    }
}
