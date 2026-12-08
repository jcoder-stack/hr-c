using System;
using System.Linq;
using System.Threading.Tasks;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class PendingAccountRowRepository_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IPendingAccountRowRepository _repository;

    public PendingAccountRowRepository_Tests() => _repository = GetRequiredService<IPendingAccountRowRepository>();

    private static PendingAccountRow Row(string account, DateOnly? dataDate, string dedupeKey)
        => new(Guid.NewGuid(), null, Guid.NewGuid(), ImportKind.Punch, account, dedupeKey, dataDate, "{}");

    [Fact]
    public async Task Groups_Row_Count_And_Date_Span_Per_Account_Within_Range_Excluding_Snapshots_From_The_Count()
    {
        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(Row("yance8", new DateOnly(2026, 8, 3), "k1"));
            await _repository.InsertAsync(Row("yance8", new DateOnly(2026, 8, 10), "k2"));
            await _repository.InsertAsync(SnapshotRow("yance8", new DateOnly(2026, 8, 20), "k5"));
            await _repository.InsertAsync(Row("yance9", new DateOnly(2026, 9, 2), "k3"));
            await _repository.InsertAsync(Row("yance7", null, "k4"));
        });

        var result = await WithUnitOfWorkAsync(() => _repository.GetAccountsInRangeAsync(new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31)));

        var range = result.ShouldHaveSingleItem();
        range.Account.ShouldBe("yance8");
        range.RowCount.ShouldBe(2);
        range.FirstDate.ShouldBe(new DateOnly(2026, 8, 3));
        range.LastDate.ShouldBe(new DateOnly(2026, 8, 20));
    }

    private static PendingAccountRow SnapshotRow(string account, DateOnly dataDate, string dedupeKey)
        => new(Guid.NewGuid(), null, Guid.NewGuid(), ImportKind.Punch, account, dedupeKey, dataDate, "{\"t\":\"snapshot\",\"v\":{}}");

    [Fact]
    public async Task Counts_By_Account_And_Batch_Groups_Exclude_Rule_Snapshots()
    {
        var batchId = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(new PendingAccountRow(Guid.NewGuid(), null, batchId, ImportKind.Punch, "yance8", "k1", new DateOnly(2026, 8, 3), "{}"));
            await _repository.InsertAsync(new PendingAccountRow(Guid.NewGuid(), null, batchId, ImportKind.Punch, "yance8", "k2", new DateOnly(2026, 8, 20), "{\"t\":\"snapshot\",\"v\":{}}"));
        });

        (await WithUnitOfWorkAsync(() => _repository.CountByAccountsAsync(new[] { "yance8" })))["yance8"].ShouldBe(1);
        var group = (await WithUnitOfWorkAsync(() => _repository.GetBatchGroupsByAccountsAsync(new[] { "yance8" }))).ShouldHaveSingleItem();
        group.Account.ShouldBe("yance8");
        group.ImportBatchId.ShouldBe(batchId);
        group.RowCount.ShouldBe(1);
    }

    [Fact]
    public async Task Count_By_Batches_Counts_Distinct_Accounts_And_Rows_Of_Those_Batches_Only_Excluding_Snapshots()
    {
        var batch = Guid.NewGuid();
        var other = Guid.NewGuid();
        PendingAccountRow In(Guid batchId, string account, string key, string payload = "{}", DateOnly? date = null)
            => new(Guid.NewGuid(), null, batchId, ImportKind.Punch, account, key, date ?? new DateOnly(2026, 8, 3), payload);
        await WithUnitOfWorkAsync(async () =>
        {
            await _repository.InsertAsync(In(batch, "yance8", "k1"));
            await _repository.InsertAsync(In(batch, "yance8", "k2"));
            await _repository.InsertAsync(In(batch, "yance9", "k3"));
            await _repository.InsertAsync(In(batch, "yance7", "k4", "{\"t\":\"snapshot\",\"v\":{}}"));
            await _repository.InsertAsync(In(other, "yance6", "k5"));
        });

        var (accounts, rows) = await WithUnitOfWorkAsync(() => _repository.CountByBatchesAsync(new[] { batch }));

        accounts.ShouldBe(2);
        rows.ShouldBe(3);
        (await WithUnitOfWorkAsync(() => _repository.CountByBatchesAsync(Array.Empty<Guid>()))).ShouldBe((0, 0));
    }
}
