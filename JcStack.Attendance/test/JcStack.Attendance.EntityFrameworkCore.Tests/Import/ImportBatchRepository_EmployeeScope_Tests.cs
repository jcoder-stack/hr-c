using System;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Import;

public class ImportBatchRepository_EmployeeScope_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly Guid A = AttendanceTestData.EmployeeAId, B = AttendanceTestData.EmployeeBId;
    private static readonly DateOnly From = new(2026, 10, 1), FileEnd = new(2026, 10, 25), OwnEnd = new(2026, 11, 5);
    private readonly IImportBatchRepository _repository;

    public ImportBatchRepository_EmployeeScope_Tests() => _repository = GetRequiredService<IImportBatchRepository>();

    private Task InsertAsync(ImportBatch batch) => WithUnitOfWorkAsync(() => _repository.InsertAsync(batch, autoSave: true));

    private static ImportBatch PerEmployee(Guid employeeId, DateOnly to)
        => new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "sync-" + employeeId, dryRun: false, ImportBatchOrigin.Sync, Guid.NewGuid(), employeeId)
            .Complete(1, 1, 0, 0, 0, 0, From, to);

    [Fact]
    public async Task Per_Employee_Batches_Alone_Leave_Every_Period_Wide_Query_Empty()
    {
        await InsertAsync(PerEmployee(A, OwnEnd));

        (await WithUnitOfWorkAsync(() => _repository.GetPunchDataEndAsync())).ShouldBeNull();
        (await WithUnitOfWorkAsync(() => _repository.GetCoverageAsync(From, OwnEnd))).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => _repository.GetLastChangedAtAsync(From, OwnEnd))).ShouldBeNull();
        (await WithUnitOfWorkAsync(() => _repository.FindLatestAsync(ImportKind.Punch))).ShouldBeNull();
        (await WithUnitOfWorkAsync(() => _repository.FindLatestIntersectingAsync(ImportKind.Punch, From, OwnEnd))).ShouldBeNull();
        // 导入记录页选「同步」来源时要看得到它们
        (await WithUnitOfWorkAsync(() => _repository.GetCountAsync(ImportKind.Punch, null, ImportBatchOrigin.Sync))).ShouldBe(1);
    }

    [Fact]
    public async Task Whole_File_Batch_Stays_The_Period_Wide_Answer_Next_To_Per_Employee_Batches()
    {
        var file = new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "punch.xlsx", dryRun: false).Complete(1, 1, 0, 0, 0, 0, From, FileEnd);
        await InsertAsync(file);
        await InsertAsync(PerEmployee(A, OwnEnd));

        (await WithUnitOfWorkAsync(() => _repository.GetPunchDataEndAsync())).ShouldBe(FileEnd);
        (await WithUnitOfWorkAsync(() => _repository.FindLatestAsync(ImportKind.Punch)))!.Id.ShouldBe(file.Id);
        (await WithUnitOfWorkAsync(() => _repository.FindLatestIntersectingAsync(ImportKind.Punch, From, OwnEnd)))!.Id.ShouldBe(file.Id);
        var coverage = (await WithUnitOfWorkAsync(() => _repository.GetCoverageAsync(From, OwnEnd))).Single();
        coverage.CoveredThrough.ShouldBe(FileEnd);
        coverage.LastBatchId.ShouldBe(file.Id);
    }

    [Fact]
    public async Task Employee_Ends_Are_The_Latest_Per_Employee_Batch_And_Missing_For_Others()
    {
        await InsertAsync(PerEmployee(A, new DateOnly(2026, 11, 2)));
        await InsertAsync(PerEmployee(A, OwnEnd));
        await InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "dry", dryRun: true, ImportBatchOrigin.Sync, Guid.NewGuid(), B).Complete(1, 1, 0, 0, 0, 0, From, OwnEnd));

        var ends = await WithUnitOfWorkAsync(() => _repository.GetEmployeePunchDataEndsAsync(new[] { A, B }));

        ends.ShouldBe(new System.Collections.Generic.Dictionary<Guid, DateOnly> { [A] = OwnEnd });
    }

    [Fact]
    public async Task Sync_Batch_Without_Any_Change_Does_Not_Count_As_A_Data_Change()
    {
        await InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "sync", dryRun: false, ImportBatchOrigin.Sync, Guid.NewGuid())
            .Complete(10, 0, 0, 0, 10, 0, From, FileEnd));
        (await WithUnitOfWorkAsync(() => _repository.GetLastChangedAtAsync(From, FileEnd))).ShouldBeNull();

        await InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "sync2", dryRun: false, ImportBatchOrigin.Sync, Guid.NewGuid())
            .Complete(10, 1, 0, 0, 9, 0, From, FileEnd));
        (await WithUnitOfWorkAsync(() => _repository.GetLastChangedAtAsync(From, FileEnd))).ShouldNotBeNull();
    }

    [Fact]
    public async Task Frontline_Clerk_Sheet_Batch_Does_Not_Count_As_A_Data_Change()
    {
        await InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.FrontlineSheet, "文员表.xlsx", dryRun: false, ImportBatchOrigin.Upload, Guid.NewGuid())
            .Complete(10, 10, 0, 0, 0, 0, From, FileEnd));

        (await WithUnitOfWorkAsync(() => _repository.GetLastChangedAtAsync(From, FileEnd))).ShouldBeNull();
        (await WithUnitOfWorkAsync(() => _repository.GetLastFrontlineSheetChangedAtAsync(From, FileEnd))).ShouldNotBeNull();
    }

    [Fact]
    public async Task Employee_Last_Synced_At_Looks_Only_At_That_Employees_Live_Batches_In_Range()
    {
        var own = PerEmployee(A, OwnEnd);
        await InsertAsync(own);
        await InsertAsync(PerEmployee(B, OwnEnd));
        await InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "dry", dryRun: true, ImportBatchOrigin.Sync, Guid.NewGuid(), A).Complete(1, 1, 0, 0, 0, 0, From, OwnEnd));
        await InsertAsync(new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "earlier", dryRun: false, ImportBatchOrigin.Sync, Guid.NewGuid(), A).Complete(1, 1, 0, 0, 0, 0, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30)));

        (await WithUnitOfWorkAsync(() => _repository.GetEmployeeLastSyncedAtAsync(A, From, OwnEnd))).ShouldBe(own.CreationTime);
        (await WithUnitOfWorkAsync(() => _repository.GetEmployeeLastSyncedAtAsync(A, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)))).ShouldBeNull();
    }
}
