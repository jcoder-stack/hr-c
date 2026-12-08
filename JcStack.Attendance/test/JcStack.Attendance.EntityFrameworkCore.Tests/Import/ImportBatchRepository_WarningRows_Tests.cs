using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class ImportBatchRepository_WarningRows_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IImportBatchRepository _repository;

    public ImportBatchRepository_WarningRows_Tests() => _repository = GetRequiredService<IImportBatchRepository>();

    [Fact]
    public async Task Only_The_Batch_Level_Warnings_Of_The_Asked_Batches_Come_Back()
    {
        var asked = Guid.NewGuid();
        var other = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            var batch = new ImportBatch(asked, null, ImportKind.Punch, "punch.xlsx", dryRun: false)
                .AddRow(Guid.NewGuid(), 1, ImportRowOutcome.Failed, null, "a1", "坏行一")
                .AddRow(Guid.NewGuid(), 2, ImportRowOutcome.Failed, null, "a2", "坏行二")
                .AddRow(Guid.NewGuid(), 3, ImportRowOutcome.Warning, null, "a3", "行级提示")
                .AddRow(Guid.NewGuid(), 0, ImportRowOutcome.Warning, null, null, "整批提示")
                .Complete(3, 0, 0, 0, 0, 2, null, null);
            await _repository.InsertAsync(batch, autoSave: true);
            var unasked = new ImportBatch(other, null, ImportKind.Punch, "other.xlsx", dryRun: false)
                .AddRow(Guid.NewGuid(), 0, ImportRowOutcome.Warning, null, null, "别的批次")
                .Complete(0, 0, 0, 0, 0, 0, null, null);
            await _repository.InsertAsync(unasked, autoSave: true);
        });

        var rows = await WithUnitOfWorkAsync(() => _repository.GetBatchWarningRowsAsync(new[] { asked }));

        rows.Select(r => r.Message).ShouldBe(new[] { "整批提示" });
        (await WithUnitOfWorkAsync(() => _repository.GetBatchWarningRowsAsync(Array.Empty<Guid>()))).ShouldBeEmpty();
    }
}
