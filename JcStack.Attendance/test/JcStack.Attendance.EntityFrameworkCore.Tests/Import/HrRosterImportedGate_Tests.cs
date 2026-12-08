using System;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace JcStack.Attendance.Import;

public class HrRosterImportedGate_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly HrRosterImportedGate _gate;

    public HrRosterImportedGate_Tests()
    {
        TestHrRosterImportedGate.Enforce();
        _gate = GetRequiredService<HrRosterImportedGate>();
    }

    private async Task ImportMonthAsync(DateOnly month, bool dryRun = false)
    {
        var manager = GetRequiredService<ImportBatchManager>();
        var batch = manager.Create(ImportKind.HrRoster, "hr-roster.xlsx", dryRun);
        manager.Record(batch, Array.Empty<ImportOutcome>(), month, month.AddMonths(1).AddDays(-1));
        await WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().InsertAsync(batch, autoSave: true));
    }

    [Fact]
    public async Task Dry_Run_Roster_Does_Not_Count()
    {
        await ImportMonthAsync(new DateOnly(2026, 8, 1), dryRun: true);

        await Should.ThrowAsync<BusinessException>(() => WithUnitOfWorkAsync(() => _gate.EnsureRosterImportedAsync()));
    }
}
