using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settlement;
using Volo.Abp;
using Volo.Abp.Timing;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class ImportRollback_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly ImportBatchManager _batchManager;
    private readonly IImportBatchRepository _batches;
    private readonly EmployeeRuleSpanManager _ruleSpans;
    private readonly IEmployeeRuleSpanRepository _spans;

    public ImportRollback_Tests()
    {
        _batchManager = GetRequiredService<ImportBatchManager>();
        _batches = GetRequiredService<IImportBatchRepository>();
        _ruleSpans = GetRequiredService<EmployeeRuleSpanManager>();
        _spans = GetRequiredService<IEmployeeRuleSpanRepository>();
    }

    private static DateOnly D(int day) => new(2026, 8, day);

    private static List<(DateOnly Date, string RuleName)> Days(string ruleName, int from, int to)
        => Enumerable.Range(from, to - from + 1).Select(d => (D(d), ruleName)).ToList();

    private async Task<Guid> ImportAsync(Guid employeeId, IReadOnlyCollection<(DateOnly Date, string RuleName)> observations)
    {
        var batch = await WithUnitOfWorkAsync(async () =>
        {
            var created = _batchManager.Create(ImportKind.Punch, "punch.xlsx", dryRun: false);
            await _batches.InsertAsync(created);
            return created;
        });
        await WithUnitOfWorkAsync(() => _ruleSpans.RecordManyAsync(batch.Id, ImportBatchOrigin.Upload,
            new Dictionary<Guid, IReadOnlyCollection<(DateOnly Date, string RuleName)>> { [employeeId] = observations }));
        return batch.Id;
    }

    [Fact]
    public async Task Should_Rebuild_Rule_Spans_From_The_Remaining_Batches_When_A_Batch_Is_Rolled_Back()
    {
        var employeeId = Guid.NewGuid();
        var first = await ImportAsync(employeeId, Days("X", 1, 10));
        var second = await ImportAsync(employeeId, Days("Y", 11, 20));
        (await SpansOfAsync(employeeId)).ShouldBe(new[] { ("X", D(1), D(10)), ("Y", D(11), D(20)) });

        await RollbackAsync(second);
        (await SpansOfAsync(employeeId)).ShouldBe(new[] { ("X", D(1), D(10)) });

        await RollbackAsync(first);
        (await SpansOfAsync(employeeId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Should_Keep_Spans_Whose_Observations_Are_Far_Outside_The_Rolled_Back_Window()
    {
        // 重并只取被撤窗口附近的观测：远在窗口之外的旧段没有观测陪跑，也必须原样留着
        var employeeId = Guid.NewGuid();
        await ImportAsync(employeeId, [(new DateOnly(2025, 1, 5), "X"), (new DateOnly(2025, 1, 6), "X")]);
        var recent = await ImportAsync(employeeId, [(new DateOnly(2026, 9, 1), "Y"), (new DateOnly(2026, 9, 2), "Y")]);

        await RollbackAsync(recent);

        (await SpansOfAsync(employeeId)).ShouldBe(new[] { ("X", new DateOnly(2025, 1, 5), new DateOnly(2025, 1, 6)) });
    }

    private Task RollbackAsync(Guid batchId)
        => WithUnitOfWorkAsync(async () => await _batchManager.RollbackAsync(await _batches.GetAsync(batchId)));

    private async Task<List<(string RuleName, DateOnly From, DateOnly To)>> SpansOfAsync(Guid employeeId)
        => (await WithUnitOfWorkAsync(() => _spans.GetListByEmployeeAsync(employeeId)))
            .OrderBy(s => s.DateFrom).Select(s => (s.RuleName, s.DateFrom, s.DateTo)).ToList();

    private async Task<ImportBatch> CreateBatchAsync(ImportKind kind, bool dryRun = false, DateOnly? from = null, DateOnly? to = null,
        ImportBatchOrigin origin = ImportBatchOrigin.Upload)
        => await WithUnitOfWorkAsync(async () =>
        {
            var b = _batchManager.Create(kind, "leave.xlsx", dryRun, origin: origin, syncRunId: origin == ImportBatchOrigin.Sync ? Guid.NewGuid() : null);
            b.Complete(0, 0, 0, 0, 0, 0, from, to);
            return await _batches.InsertAsync(b);
        });

    [Fact]
    public async Task Only_The_Latest_Batch_Of_A_Kind_Can_Be_Rolled_Back()
    {
        var first = await CreateBatchAsync(ImportKind.Leave);
        await CreateBatchAsync(ImportKind.Leave, dryRun: true);
        var second = await CreateBatchAsync(ImportKind.Leave);
        await CreateBatchAsync(ImportKind.Outing);

        var ex = await Should.ThrowAsync<BusinessException>(() => RollbackAsync(first.Id));
        ex.Code.ShouldBe(AttendanceErrorCodes.ImportBatchSuperseded); ex.Data["LatestBatchId"].ShouldBe(second.Id);

        await RollbackAsync(second.Id);
        await RollbackAsync(first.Id);
        (await WithUnitOfWorkAsync(() => _batches.GetAsync(first.Id))).Status.ShouldBe(ImportBatchStatus.RolledBack);
    }

    [Fact]
    public async Task Sync_Batches_Cannot_Be_Rolled_Back_And_Do_Not_Block_Upload_Batches()
    {
        var upload = await CreateBatchAsync(ImportKind.Leave);
        var sync = await CreateBatchAsync(ImportKind.Leave, origin: ImportBatchOrigin.Sync);

        sync.CanRollback.ShouldBeFalse();
        (await Should.ThrowAsync<BusinessException>(() => RollbackAsync(sync.Id))).Code.ShouldBe(AttendanceErrorCodes.ImportBatchFromSync);
        (await WithUnitOfWorkAsync(() => _batches.GetAsync(sync.Id))).Status.ShouldBe(ImportBatchStatus.Imported);

        await RollbackAsync(upload.Id);
        (await WithUnitOfWorkAsync(() => _batches.GetAsync(upload.Id))).Status.ShouldBe(ImportBatchStatus.RolledBack);
    }

    [Fact]
    public async Task Rollback_Ignores_Periods_Closed_Before_The_Batch_Was_Imported()
    {
        var periods = GetRequiredService<IAttendancePeriodRepository>();
        var now = GetRequiredService<IClock>().Now;   // 批次的 CreationTime 来自同一个时钟
        var jul = new AttendancePeriod(Guid.NewGuid(), null, "2026-07", new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31));
        jul.Close(null, now.AddDays(-1), 480);
        await WithUnitOfWorkAsync(() => periods.InsertAsync(jul));
        var wide = await CreateBatchAsync(ImportKind.Leave, from: new DateOnly(2026, 7, 31), to: new DateOnly(2026, 8, 3));
        await RollbackAsync(wide.Id);
        (await WithUnitOfWorkAsync(() => _batches.GetAsync(wide.Id))).Status.ShouldBe(ImportBatchStatus.RolledBack);

        var late = await CreateBatchAsync(ImportKind.Leave, from: new DateOnly(2026, 8, 1), to: new DateOnly(2026, 8, 3));
        var aug = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        aug.Close(null, now.AddDays(1), 480);
        await WithUnitOfWorkAsync(() => periods.InsertAsync(aug));
        (await Should.ThrowAsync<BusinessException>(() => RollbackAsync(late.Id))).Code.ShouldBe(AttendanceErrorCodes.PeriodClosed);
    }

    [Fact]
    public async Task Rolling_Back_A_Schedule_Batch_Deletes_Both_Kinds_Of_Rows_It_Created()
    {
        var assignments = GetRequiredService<IEmployeeAssignmentRepository>();
        var overrides = GetRequiredService<IScheduleOverrideRepository>();
        var employeeId = AttendanceTestData.EmployeeAId;
        var batch = await CreateBatchAsync(ImportKind.Schedule, from: D(1), to: D(3));
        var other = Guid.NewGuid();
        await WithUnitOfWorkAsync(async () =>
        {
            await assignments.InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, employeeId, Guid.NewGuid(), D(1), D(3), AssignmentSource.Manual, null, null, batch.Id), autoSave: true);
            await overrides.InsertAsync(new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, employeeId, D(2), ScheduleOverrideKind.RestDay, null, null, batch.Id), autoSave: true);
            await overrides.InsertAsync(new ScheduleOverride(Guid.NewGuid(), null, ScheduleOverrideScope.Employee, employeeId, D(9), ScheduleOverrideKind.RestDay, null, null, other), autoSave: true);
        });

        await RollbackAsync(batch.Id);

        (await WithUnitOfWorkAsync(() => assignments.GetListByBatchAsync(batch.Id))).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => overrides.GetListByBatchAsync(batch.Id))).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => overrides.GetListByBatchAsync(other))).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Rolling_Back_A_Batch_Deletes_Its_Staged_Rows()
    {
        var pending = GetRequiredService<IPendingAccountRowRepository>();
        var earlier = await CreateBatchAsync(ImportKind.Leave);
        var batch = await CreateBatchAsync(ImportKind.Leave);
        await WithUnitOfWorkAsync(async () =>
        {
            await pending.InsertAsync(new PendingAccountRow(Guid.NewGuid(), null, earlier.Id, ImportKind.Leave, "u9", "a|L-1", D(1), "{}"), autoSave: true);
            await pending.InsertAsync(new PendingAccountRow(Guid.NewGuid(), null, batch.Id, ImportKind.Leave, "u9", "a|L-2", D(2), "{}"), autoSave: true);
        });

        await RollbackAsync(batch.Id);

        (await WithUnitOfWorkAsync(() => pending.GetListByAccountAsync("u9"))).ShouldHaveSingleItem().ImportBatchId.ShouldBe(earlier.Id);
    }

    [Fact]
    public async Task Hr_Roster_Batches_Cannot_Be_Rolled_Back()
    {
        var batch = await CreateBatchAsync(ImportKind.HrRoster, from: D(1), to: D(31));

        batch.CanRollback.ShouldBeFalse();
        (await Should.ThrowAsync<BusinessException>(() => RollbackAsync(batch.Id))).Code
            .ShouldBe(AttendanceErrorCodes.ImportBatchRollbackNotSupported);
        (await WithUnitOfWorkAsync(() => _batches.GetAsync(batch.Id))).Status.ShouldBe(ImportBatchStatus.Imported);
    }
}
