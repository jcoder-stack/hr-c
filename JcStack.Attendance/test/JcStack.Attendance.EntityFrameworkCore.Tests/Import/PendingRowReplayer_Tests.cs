using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Shouldly;
using Volo.Abp.Timing;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class PendingRowReplayer_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly AttendanceImportPipeline _pipeline;
    private readonly PendingRowReplayer _replayer;
    private readonly IPunchRecordRepository _punches;
    private readonly IImportBatchRepository _batches;
    private readonly IPendingAccountRowRepository _pendingRows;
    private readonly IEmployeeRepository _employees;

    public PendingRowReplayer_Tests()
    {
        _pipeline = GetRequiredService<AttendanceImportPipeline>();
        _replayer = GetRequiredService<PendingRowReplayer>();
        _punches = GetRequiredService<IPunchRecordRepository>();
        _batches = GetRequiredService<IImportBatchRepository>();
        _pendingRows = GetRequiredService<IPendingAccountRowRepository>();
        _employees = GetRequiredService<IEmployeeRepository>();
    }

    private static readonly DateOnly Day1 = new(2026, 8, 3);
    private static readonly DateOnly Day2 = new(2026, 8, 4);
    private const string Account = "u9";

    private static PunchParseResult Punches() => new(
        new List<PunchRow>
        {
            new(1, Account, "员工九", "公司/组A", "考勤组1", "上班打卡", Day1, TimeSpan.FromHours(8), false, "正常"),
            new(2, Account, "员工九", "公司/组A", "考勤组1", "下班打卡", Day2, TimeSpan.FromHours(18), false, "正常"),
            new(3, Account, "员工九", "公司/组A", "考勤组1", "上班打卡", Day2, null, false, "未打卡")
        },
        Array.Empty<ImportRowError>(),
        new List<PunchSnapshotRow> { new(Account, Day1, "考勤组1", null) },
        DeclaredUtcOffsetHours: null);

    private Task<ImportBatch> ImportPunchesAsync()
        => _pipeline.RunAsync(new ImportPayload(ImportKind.Punch, "punch.xlsx", false, Punches()));

    private async Task<Guid> BindAsync()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, Account);
        return (await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, Account)))!.Id;
    }

    private Task<ReplayResult> ReplayAsync(Guid employeeId) => WithUnitOfWorkAsync(() => _replayer.ReplayAsync(Account, employeeId));

    private Task<List<PunchRecord>> PunchesOfAsync(Guid employeeId)
        => WithUnitOfWorkAsync(async () => (await _punches.GetListAsync()).Where(p => p.EmployeeId == employeeId).ToList());

    private Task<ImportBatch> BatchAsync(Guid id) => WithUnitOfWorkAsync(() => _batches.GetAsync(id));

    private Task<List<PendingAccountRow>> StagedAsync() => WithUnitOfWorkAsync(() => _pendingRows.GetListByAccountAsync(Account));

    [Fact]
    public async Task Replays_Staged_Punches_Into_The_Original_Batch()
    {
        var batch = await ImportPunchesAsync();
        var employeeId = await BindAsync();

        var result = await ReplayAsync(employeeId);

        result.Created.ShouldBe(2);
        result.BatchIds.ShouldBe(new[] { batch.Id });
        (await PunchesOfAsync(employeeId)).ShouldAllBe(p => p.ImportBatchId == batch.Id);
        (await PunchesOfAsync(employeeId)).Count.ShouldBe(2);
        var reloaded = await BatchAsync(batch.Id);
        reloaded.Created.ShouldBe(batch.Created + 2);
        reloaded.Skipped.ShouldBe(batch.Skipped - 2);
        reloaded.Skips.ShouldNotContain(s => s.Reason == ImportSkipReason.AccountNotBound);
        reloaded.Skips.Sum(s => s.Count).ShouldBe(reloaded.Skipped);
        (await StagedAsync()).ShouldBeEmpty();
        var spans = await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRuleSpanRepository>().GetListByEmployeeAsync(employeeId));
        spans.Select(s => (s.RuleName, s.DateFrom, s.DateTo)).ShouldBe(new[] { ("考勤组1", Day1, Day1) });
    }

    [Fact]
    public async Task Replayed_Punch_Duplicating_An_Existing_Minute_Is_Not_Doubled()
    {
        await ImportPunchesAsync();
        var employeeId = await BindAsync();
        var tz = await GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
        var minute = WeComTimeParser.ToUtc(Day1, TimeSpan.FromHours(8), tz);
        await WithUnitOfWorkAsync(() => _punches.InsertAsync(
            new PunchRecord(Guid.NewGuid(), null, employeeId, minute, PunchSource.Makeup, PunchKind.Normal, "makeup-1", null, null)));

        var result = await ReplayAsync(employeeId);

        result.Created.ShouldBe(1);
        result.SkippedOther.ShouldBe(1);
        (await PunchesOfAsync(employeeId)).Count(p => p.PunchTimeUtc == minute).ShouldBe(1);
    }

    [Fact]
    public async Task Rows_In_A_Closed_Period_Are_Reported_Not_Written()
    {
        var batch = await ImportPunchesAsync();
        var employeeId = await BindAsync();
        var aug = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        aug.Close(null, GetRequiredService<IClock>().Now, 480);
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(aug));

        var result = await ReplayAsync(employeeId);

        result.SkippedClosed.ShouldBe(2);
        result.Created.ShouldBe(0);
        result.BatchIds.ShouldBeEmpty();
        (await PunchesOfAsync(employeeId)).ShouldBeEmpty();
        var reloaded = await BatchAsync(batch.Id);
        reloaded.Skipped.ShouldBe(batch.Skipped);
        reloaded.Skips.ShouldNotContain(s => s.Reason == ImportSkipReason.AccountNotBound);
        reloaded.Skips.Single(s => s.Reason == ImportSkipReason.PeriodClosed).Count.ShouldBe(2);
        reloaded.Rows.Count(r => r.Outcome == ImportRowOutcome.Skipped && r.Message.Contains("已封账")).ShouldBe(2);
        (await StagedAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Rolled_Back_Batch_Rows_Are_Dropped_Not_Replayed()
    {
        var batch = await ImportPunchesAsync();
        await WithUnitOfWorkAsync(async () => await GetRequiredService<ImportBatchManager>().RollbackAsync(await _batches.GetAsync(batch.Id)));
        // 回滚本身会清掉本批暂存行；这里补一条指向已回滚批次的暂存行，模拟回滚与暂存交错留下的残行
        var row = Punches().Rows[0];
        await WithUnitOfWorkAsync(() => _pendingRows.InsertAsync(new PendingAccountRow(Guid.NewGuid(), null, batch.Id, ImportKind.Punch, Account,
            "p|2026-08-03 08:00", Day1, PendingRowCodec.Encode(row))));
        var employeeId = await BindAsync();

        var result = await ReplayAsync(employeeId);

        result.BatchIds.ShouldBeEmpty();
        (await PunchesOfAsync(employeeId)).ShouldBeEmpty();
        (await StagedAsync()).ShouldBeEmpty();
        (await BatchAsync(batch.Id)).Created.ShouldBe(batch.Created);
    }

    [Fact]
    public async Task Rolling_Back_The_Original_Batch_Removes_Replayed_Punches()
    {
        var batch = await ImportPunchesAsync();
        var employeeId = await BindAsync();
        await ReplayAsync(employeeId);
        (await PunchesOfAsync(employeeId)).Count.ShouldBe(2);

        await WithUnitOfWorkAsync(async () => await GetRequiredService<ImportBatchManager>().RollbackAsync(await _batches.GetAsync(batch.Id)));

        (await PunchesOfAsync(employeeId)).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRuleSpanRepository>().GetListByEmployeeAsync(employeeId))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Only_Rows_Skipped_For_An_Unbound_Account_Are_Staged_And_Replayed()
    {
        var aug = new AttendancePeriod(Guid.NewGuid(), null, "2026-08", new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31));
        aug.Close(null, GetRequiredService<IClock>().Now, 480);
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(aug));
        var sep1 = new DateOnly(2026, 9, 7); var sep2 = new DateOnly(2026, 9, 8);
        var open = new LeaveRow(new ApprovalHead(2, "L-u8-1", "u8", "员工八", WeComApprovalStatus.Approved, null, null, null, null),
            null, "事假", RequestGranularity.HalfDay, sep1, sep2, DayPart.Morning, DayPart.Afternoon, null, null, "2天", 2m, DurationUnit.Days);
        var closed = new LeaveRow(new ApprovalHead(3, "L-u9-1", Account, "员工九", WeComApprovalStatus.Approved, null, null, null, null),
            null, "事假", RequestGranularity.HalfDay, Day1, Day2, DayPart.Morning, DayPart.Afternoon, null, null, "2天", 2m, DurationUnit.Days);

        var batch = await _pipeline.RunAsync(new ImportPayload(ImportKind.Leave, "leave.xlsx", false,
            new ApprovalParseResult<LeaveRow>(new[] { open, closed }, Array.Empty<ImportRowError>())));

        batch.Skips.Single(s => s.Reason == ImportSkipReason.PeriodClosed).Count.ShouldBe(1);
        batch.Skips.Single(s => s.Reason == ImportSkipReason.AccountNotBound).Count.ShouldBe(1);
        (await StagedAsync()).ShouldBeEmpty();
        (await WithUnitOfWorkAsync(() => _pendingRows.GetListByAccountAsync("u8"))).ShouldHaveSingleItem();

        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u8");
        var employeeId = (await WithUnitOfWorkAsync(() => _employees.FindByExternalIdAsync(ExternalIdProvider.WeCom, "u8")))!.Id;
        var result = await WithUnitOfWorkAsync(() => _replayer.ReplayAsync("u8", employeeId));

        result.Created.ShouldBe(1);
        var reloaded = await BatchAsync(batch.Id);
        reloaded.Skips.ShouldNotContain(s => s.Reason == ImportSkipReason.AccountNotBound);
        reloaded.Skips.Single(s => s.Reason == ImportSkipReason.PeriodClosed).Count.ShouldBe(1);
        reloaded.Skipped.ShouldBe(1);
        reloaded.Created.ShouldBe(1);
    }
}
