using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class MakeupImporter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private readonly MakeupImporter _importer;
    private readonly PunchImporter _punchImporter;
    private readonly EmployeeDirectorySync _sync;
    private readonly IMakeupRequestRepository _requests;
    private readonly IPunchRecordRepository _punches;

    public MakeupImporter_Tests()
    {
        _importer = GetRequiredService<MakeupImporter>();
        _punchImporter = GetRequiredService<PunchImporter>();
        _sync = GetRequiredService<EmployeeDirectorySync>();
        _requests = GetRequiredService<IMakeupRequestRepository>();
        _punches = GetRequiredService<IPunchRecordRepository>();
    }

    private async Task ImportPunchesAsync()
    {
        using var stream = File.OpenRead(FixturePaths.WeCom("punch.xlsx"));
        var parsed = new WeComPunchFormat().Parse(new MiniExcelWeComFileReader(), stream);
        await WithUnitOfWorkAsync(async () =>
        {
            var dir = await _sync.LookupAsync(parsed.Rows.Select(r => r.Account).Distinct().Select(a => new DirectoryEntry(a, null, null)).ToList(), dryRun: false);
            await _punchImporter.ApplyAsync(await _punchImporter.PlanAsync(parsed, dir.EmployeeIdsByAccount, Guid.NewGuid(), Shanghai));
        });
    }

    private async Task<ImportPlan<MakeupRequest>> ImportMakeupAsync(string file, Guid batchId)
    {
        using var stream = File.OpenRead(FixturePaths.WeCom(file));
        var parsed = new WeComMakeupFormat().Parse(new MiniExcelWeComFileReader(), stream);
        return await WithUnitOfWorkAsync(async () =>
        {
            var dir = await _sync.LookupAsync(parsed.Rows.Select(r => new DirectoryEntry(r.Account, null, null)).ToList(), dryRun: false);
            var plan = await _importer.PlanAsync(parsed, dir.EmployeeIdsByAccount, batchId, Shanghai);
            await _importer.ApplyAsync(plan);
            return plan;
        });
    }

    [Fact]
    public async Task Makeup_Punch_Follows_The_Request_Through_Approval_Revocation_And_Reapproval()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");
        await ImportPunchesAsync();
        var plan = await ImportMakeupAsync("makeup.xlsx", Guid.NewGuid());

        plan.Count(ImportAction.Created).ShouldBe(4);   // 含一条已撤销的，只落单不生成打卡
        plan.Count(ImportAction.Failed).ShouldBe(0);
        plan.Count(ImportAction.Skipped).ShouldBe(0);
        (await WithUnitOfWorkAsync(() => _requests.FindByExternalIdAsync("202608050004")))!.CreatedPunchRecordId.ShouldBeNull();
        var merged = await WithUnitOfWorkAsync(() => _requests.FindByExternalIdAsync("202608050001"));
        merged!.CreatedPunchRecordId.ShouldBeNull();   // 打卡文件已含 18:00 正常(补卡)
        var created = await WithUnitOfWorkAsync(() => _requests.FindByExternalIdAsync("202608050002"));
        created!.CreatedPunchRecordId.ShouldNotBeNull();
        var punch = await WithUnitOfWorkAsync(() => _punches.FindByExternalIdAsync(PunchSource.Makeup, "202608050002"));
        punch!.Id.ShouldBe(created.CreatedPunchRecordId!.Value);
        punch.PunchTimeUtc.ShouldBe(new DateTime(2026, 8, 4, 9, 35, 0, DateTimeKind.Utc));   // 17:35 Asia/Shanghai
        punch.EmployeeId.ShouldBe(created.EmployeeId);
        // 认不出的打卡时段原样留文本，不推断上下班
        var unrecognised = await WithUnitOfWorkAsync(() => _requests.FindByExternalIdAsync("202608050003"));
        unrecognised!.PunchType.ShouldBeNull();
        unrecognised.SlotText.ShouldBe("外出-未打卡");
        unrecognised.CreatedPunchRecordId.ShouldNotBeNull();

        var revokedPlan = await ImportMakeupAsync("makeup-round2.xlsx", Guid.NewGuid());

        revokedPlan.Count(ImportAction.Revoked).ShouldBe(1);
        revokedPlan.Count(ImportAction.Updated).ShouldBe(1);
        (await WithUnitOfWorkAsync(() => _punches.FindByExternalIdAsync(PunchSource.Makeup, "202608050002"))).ShouldBeNull();
        var revoked = await WithUnitOfWorkAsync(() => _requests.FindByExternalIdAsync("202608050002"));
        revoked!.Status.ShouldBe(ImportedRequestStatus.Revoked);
        revoked.CreatedPunchRecordId.ShouldBeNull();

        var reapproved = await ImportMakeupAsync("makeup-round3.xlsx", Guid.NewGuid());

        reapproved.Count(ImportAction.Updated).ShouldBe(1);
        var request = await WithUnitOfWorkAsync(() => _requests.FindByExternalIdAsync("202608050002"));
        request!.Status.ShouldBe(ImportedRequestStatus.Approved);
        request.CreatedPunchRecordId.ShouldNotBeNull();
        (await WithUnitOfWorkAsync(() => _punches.FindByExternalIdAsync(PunchSource.Makeup, "202608050002")))!.Id.ShouldBe(request.CreatedPunchRecordId!.Value);
    }

    [Fact]
    public async Task A_Makeup_Without_A_Slot_Is_Imported_At_Its_Time_Without_Inferring_A_Type()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u002");
        var plan = await ImportMakeupAsync("makeup-no-slot.xlsx", Guid.NewGuid());

        plan.Outcomes.ShouldNotContain(o => o.Action == ImportAction.Warning && o.ExternalRecordId == "202608080001");
        var request = await WithUnitOfWorkAsync(() => _requests.FindByExternalIdAsync("202608080001"));
        request!.PunchType.ShouldBeNull();
        request.SlotText.ShouldBeNull();
        var punch = await WithUnitOfWorkAsync(() => _punches.FindByExternalIdAsync(PunchSource.Makeup, "202608080001"));
        punch!.Id.ShouldBe(request.CreatedPunchRecordId!.Value);
        punch.PunchTimeUtc.ShouldBe(request.PunchTimeUtc);
    }
}
