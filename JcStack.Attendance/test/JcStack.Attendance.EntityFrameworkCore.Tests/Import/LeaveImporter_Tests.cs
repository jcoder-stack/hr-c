using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class LeaveImporter_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private readonly LeaveImporter _importer;
    private readonly EmployeeDirectorySync _sync;
    private readonly ILeaveRequestRepository _repository;

    public LeaveImporter_Tests()
    {
        _importer = GetRequiredService<LeaveImporter>();
        _sync = GetRequiredService<EmployeeDirectorySync>();
        _repository = GetRequiredService<ILeaveRequestRepository>();
    }

    private async Task<ImportPlan<LeaveRequest>> ImportAsync(string file, Guid batchId)
    {
        using var stream = File.OpenRead(FixturePaths.WeCom(file));
        var parsed = new WeComLeaveFormat().Parse(new MiniExcelWeComFileReader(), stream);
        return await WithUnitOfWorkAsync(async () =>
        {
            var dir = await _sync.LookupAsync(parsed.Rows.Select(r => new DirectoryEntry(r.Account, null, null)).ToList(), dryRun: false);
            var plan = await _importer.PlanAsync(parsed, dir.EmployeeIdsByAccount, batchId, Shanghai);
            await _importer.ApplyAsync(plan);
            return plan;
        });
    }

    [Fact]
    public async Task Should_Create_Every_Status_Fail_Unmapped_Or_Duplicate_And_Update_Or_Revoke_On_A_Second_Round()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002");
        var plan = await ImportAsync("leave.xlsx", Guid.NewGuid());

        plan.Count(ImportAction.Created).ShouldBe(4);
        plan.Count(ImportAction.Skipped).ShouldBe(1);
        plan.Count(ImportAction.Failed).ShouldBe(3);
        plan.Outcomes.Single(o => o.ExternalRecordId == "202608010005").Message!.ShouldContain("育儿假");
        plan.Outcomes.Count(o => o.ExternalRecordId == "202608010001" && o.Action == ImportAction.Failed).ShouldBe(1);
        plan.Outcomes.Single(o => o.ExternalRecordId == "202608010004").SkipReason.ShouldBe(ImportSkipReason.AccountNotBound);   // 账号未绑定员工，不再建档

        var hourly = await WithUnitOfWorkAsync(() => _repository.FindByExternalIdAsync("202608010001"));
        hourly!.StartUtc.ShouldBe(new DateTime(2026, 8, 5, 0, 0, 0, DateTimeKind.Utc));   // 08:00 Asia/Shanghai
        hourly.LeaveType.ShouldBe(LeaveType.Personal);
        hourly.StatedText.ShouldBe("8小时");
        var half = await WithUnitOfWorkAsync(() => _repository.FindByExternalIdAsync("202608010002"));
        half!.Granularity.ShouldBe(RequestGranularity.HalfDay);
        half.EndPart.ShouldBe(DayPart.Afternoon);
        (await WithUnitOfWorkAsync(() => _repository.FindByExternalIdAsync("202608010003")))!.Status.ShouldBe(ImportedRequestStatus.Revoked);
        (await WithUnitOfWorkAsync(() => _repository.FindByExternalIdAsync("202608010006")))!.Status.ShouldBe(ImportedRequestStatus.Rejected);

        var second = await ImportAsync("leave-round2.xlsx", Guid.NewGuid());

        second.Count(ImportAction.Updated).ShouldBe(1);
        second.Count(ImportAction.Revoked).ShouldBe(1);
        second.Outcomes.Single(o => o.ExternalRecordId == "202608010004").SkipReason.ShouldBe(ImportSkipReason.AccountNotBound);
        (await WithUnitOfWorkAsync(() => _repository.FindByExternalIdAsync("202608010001")))!.Status.ShouldBe(ImportedRequestStatus.Revoked);
        (await WithUnitOfWorkAsync(() => _repository.FindByExternalIdAsync("202608010002")))!.DateTo.ShouldBe(new DateOnly(2026, 8, 12));
    }
}
