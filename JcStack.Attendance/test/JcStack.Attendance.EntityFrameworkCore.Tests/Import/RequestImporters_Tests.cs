using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Import.Parsing;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using Shouldly;
using Xunit;
using JcStack.Attendance.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class RequestImporters_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private readonly EmployeeDirectorySync _sync;
    public RequestImporters_Tests() => _sync = GetRequiredService<EmployeeDirectorySync>();

    [Fact]
    public async Task Outing_Should_Create_Approved_And_Revoked_And_Fail_One()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002");
        using var stream = File.OpenRead(FixturePaths.WeCom("outing.xlsx"));
        var parsed = new WeComOutingFormat().Parse(new MiniExcelWeComFileReader(), stream);
        var importer = GetRequiredService<OutingImporter>();
        var plan = await WithUnitOfWorkAsync(async () =>
        {
            var dir = await _sync.LookupAsync(parsed.Rows.Select(r => new DirectoryEntry(r.Account, null, null)).ToList(), false);
            var p = await importer.PlanAsync(parsed, dir.EmployeeIdsByAccount, Guid.NewGuid(), Shanghai);
            await importer.ApplyAsync(p);
            return p;
        });
        plan.Count(ImportAction.Created).ShouldBe(2); plan.Count(ImportAction.Skipped).ShouldBe(0); plan.Count(ImportAction.Failed).ShouldBe(1);
        (await WithUnitOfWorkAsync(() => GetRequiredService<IOutingRequestRepository>().FindByExternalIdAsync("202608020002")))!.Status.ShouldBe(ImportedRequestStatus.Revoked);
        var saved = await WithUnitOfWorkAsync(() => GetRequiredService<IOutingRequestRepository>().FindByExternalIdAsync("202608020001"));
        saved!.StartUtc.ShouldBe(new DateTime(2026, 8, 7, 5, 30, 0, DateTimeKind.Utc));
        saved.DateFrom.ShouldBe(new DateOnly(2026, 8, 7));
    }

    [Fact]
    public async Task BusinessTrip_Should_Create_Approved_And_Rejected_And_Fail_One()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001", "u002", "u003");
        using var stream = File.OpenRead(FixturePaths.WeCom("business-trip.xlsx"));
        var parsed = new WeComBusinessTripFormat().Parse(new MiniExcelWeComFileReader(), stream);
        var importer = GetRequiredService<BusinessTripImporter>();
        var plan = await WithUnitOfWorkAsync(async () =>
        {
            var dir = await _sync.LookupAsync(parsed.Rows.Select(r => new DirectoryEntry(r.Account, null, null)).ToList(), false);
            var p = await importer.PlanAsync(parsed, dir.EmployeeIdsByAccount, Guid.NewGuid(), Shanghai);
            await importer.ApplyAsync(p);
            return p;
        });
        plan.Count(ImportAction.Created).ShouldBe(2); plan.Count(ImportAction.Failed).ShouldBe(1); plan.Count(ImportAction.Skipped).ShouldBe(0);
        (await WithUnitOfWorkAsync(() => GetRequiredService<IBusinessTripRequestRepository>().FindByExternalIdAsync("202608030003")))!.Status.ShouldBe(ImportedRequestStatus.Rejected);
        var saved = await WithUnitOfWorkAsync(() => GetRequiredService<IBusinessTripRequestRepository>().FindByExternalIdAsync("202608030001"));
        saved!.StartPart.ShouldBe(DayPart.Morning); saved.DateTo.ShouldBe(new DateOnly(2026, 8, 14)); saved.StatedUnit.ShouldBe(DurationUnit.Days);
    }

    private static ApprovalHead Head(string no, string account, WeComApprovalStatus status, DateTime? completed = null)
        => new(1, no, account, account, status, new DateTime(2026, 7, 30, 9, 0, 0), completed ?? new DateTime(2026, 7, 30, 10, 0, 0), null, null);

    private static LeaveRow HourlyLeave(ApprovalHead head, DateTime start, DateTime end)
        => new(head, "事假", "事假", RequestGranularity.Hourly, DateOnly.FromDateTime(start), DateOnly.FromDateTime(end), null, null, start, end, "16小时", 16, DurationUnit.Hours);

    private async Task ClosePeriodAsync(string code, DateOnly from, DateOnly to)
    {
        var periods = GetRequiredService<IAttendancePeriodRepository>();
        var p = new AttendancePeriod(Guid.NewGuid(), null, code, from, to);
        p.Close(null, new DateTime(2026, 8, 5, 0, 0, 0, DateTimeKind.Utc), 480);
        await WithUnitOfWorkAsync(() => periods.InsertAsync(p));
    }

    private Task<ImportPlan<LeaveRequest>> RunLeaveAsync(params LeaveRow[] rows) => RunLeaveAsync(Guid.NewGuid(), rows);

    private async Task<ImportPlan<LeaveRequest>> RunLeaveAsync(Guid batchId, params LeaveRow[] rows)
    {
        var importer = GetRequiredService<LeaveImporter>();
        return await WithUnitOfWorkAsync(async () =>
        {
            var dir = await _sync.LookupAsync(new[] { new DirectoryEntry("u001", null, null) }, false);
            var p = await importer.PlanAsync(new ApprovalParseResult<LeaveRow>(rows, Array.Empty<ImportRowError>()), dir.EmployeeIdsByAccount, batchId, Shanghai);
            await importer.ApplyAsync(p);
            return p;
        });
    }

    private Task<LeaveRequest?> FindLeaveAsync(string no) => WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().FindByExternalIdAsync(no));

    [Fact]
    public async Task Leave_Crossing_A_Closed_Period_Is_Imported_And_Flagged()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        await ClosePeriodAsync("2026-07", new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31));
        var crossing = HourlyLeave(Head("L-CROSS", "u001", WeComApprovalStatus.Approved), new DateTime(2026, 7, 31, 8, 0, 0), new DateTime(2026, 8, 3, 17, 30, 0));
        var inside = HourlyLeave(Head("L-INSIDE", "u001", WeComApprovalStatus.Approved), new DateTime(2026, 7, 20, 8, 0, 0), new DateTime(2026, 7, 21, 17, 30, 0));

        var plan = await RunLeaveAsync(crossing, inside);

        var cross = plan.Outcomes.Single(o => o.ExternalRecordId == "L-CROSS");
        cross.Action.ShouldBe(ImportAction.Created);
        cross.Message!.ShouldContain("2026-07");
        cross.ReportOutcome.ShouldBeNull();
        var skipped = plan.Outcomes.Single(o => o.ExternalRecordId == "L-INSIDE");
        skipped.Action.ShouldBe(ImportAction.Skipped);
        skipped.ReportOutcome.ShouldBe(ImportRowOutcome.Skipped);
        (await FindLeaveAsync("L-CROSS")).ShouldNotBeNull();
        (await FindLeaveAsync("L-INSIDE")).ShouldBeNull();
    }

    [Fact]
    public async Task Older_Export_Row_Is_Skipped_And_Reapproval_Is_Reported()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        var older = new DateTime(2026, 8, 1, 10, 0, 0); var newer = new DateTime(2026, 8, 3, 10, 0, 0);
        var start = new DateTime(2026, 8, 5, 8, 0, 0); var end = new DateTime(2026, 8, 5, 17, 30, 0);

        await RunLeaveAsync(HourlyLeave(Head("L-GATE", "u001", WeComApprovalStatus.Approved, older), start, end));
        (await RunLeaveAsync(HourlyLeave(Head("L-GATE", "u001", WeComApprovalStatus.RevokedAfterApproval, newer), start, end))).Outcomes.Single().Action.ShouldBe(ImportAction.Revoked);

        var stale = await RunLeaveAsync(HourlyLeave(Head("L-GATE", "u001", WeComApprovalStatus.Approved, older), start, end.AddHours(1)));
        stale.Outcomes.Single().Action.ShouldBe(ImportAction.Skipped);
        stale.Outcomes.Single().ReportOutcome.ShouldBe(ImportRowOutcome.Skipped);
        stale.Outcomes.Single().Message!.ShouldContain("旧导出");
        var saved = await FindLeaveAsync("L-GATE");
        saved!.Status.ShouldBe(ImportedRequestStatus.Revoked);
        saved.EndUtc.ShouldBe(WeComTimeParser.ToUtc(end, Shanghai));

        var same = await RunLeaveAsync(HourlyLeave(Head("L-GATE", "u001", WeComApprovalStatus.Approved, newer), start, end));
        same.Outcomes.Single().Action.ShouldBe(ImportAction.Updated);
        same.Outcomes.Single().ReportOutcome.ShouldBe(ImportRowOutcome.Warning);
        same.Outcomes.Single().Message!.ShouldContain("恢复为已通过");
        (await FindLeaveAsync("L-GATE"))!.Status.ShouldBe(ImportedRequestStatus.Approved);

        // 驳回后又批准的也要提示
        await RunLeaveAsync(HourlyLeave(Head("L-REJ", "u001", WeComApprovalStatus.Rejected, older), start.AddDays(1), end.AddDays(1)));
        var approved = await RunLeaveAsync(HourlyLeave(Head("L-REJ", "u001", WeComApprovalStatus.Approved, newer), start.AddDays(1), end.AddDays(1)));
        approved.Outcomes.Single().Action.ShouldBe(ImportAction.Updated);
        approved.Outcomes.Single().ReportOutcome.ShouldBe(ImportRowOutcome.Warning);
        approved.Outcomes.Single().Message!.ShouldContain("已驳回");
        (await FindLeaveAsync("L-REJ"))!.Status.ShouldBe(ImportedRequestStatus.Approved);
    }

    [Fact]
    public async Task Pending_And_Rejected_Rows_Are_Stored_But_Never_Counted_As_Leave()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        var start = new DateTime(2026, 8, 5, 8, 0, 0); var end = new DateTime(2026, 8, 5, 17, 30, 0);
        var head = Head("L-PENDING", "u001", WeComApprovalStatus.Pending) with { ApprovalComment = "部门经理 审批中" };
        var pending = await RunLeaveAsync(HourlyLeave(head, start, end));
        pending.Outcomes.Single().Action.ShouldBe(ImportAction.Created);
        pending.Outcomes.Single().Message!.ShouldContain("审批中");

        var stored = await FindLeaveAsync("L-PENDING");
        stored!.Status.ShouldBe(ImportedRequestStatus.Pending);
        stored.ApprovalComment.ShouldBe("部门经理 审批中");
        var counted = await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>()
            .GetListAsync(stored.EmployeeId, new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 31), ImportedRequestStatus.Approved));
        counted.ShouldBeEmpty();

        // 已生效的申请被退回重审时，库里那条要跟着改状态，否则核算还按已批准算
        await RunLeaveAsync(HourlyLeave(Head("L-BACK", "u001", WeComApprovalStatus.Approved, new DateTime(2026, 8, 1, 10, 0, 0)), start, end));
        var back = await RunLeaveAsync(HourlyLeave(Head("L-BACK", "u001", WeComApprovalStatus.Pending, new DateTime(2026, 8, 3, 10, 0, 0)), start, end));
        back.Outcomes.Single().Action.ShouldBe(ImportAction.Revoked);
        (await FindLeaveAsync("L-BACK"))!.Status.ShouldBe(ImportedRequestStatus.Pending);
    }

    /// <summary>「不影响后续导入」靠数据模型保证：手工单的外部编号带 MAN- 前缀、批次为空，导入的更新与回滚都匹配不到它。</summary>
    [Fact]
    public async Task Manual_Records_Survive_Import_Updates_And_Rollback()
    {
        await DirectorySeed.SeedWeComAsync(ServiceProvider, "u001");
        var start = new DateTime(2026, 8, 7, 8, 0, 0); var end = new DateTime(2026, 8, 7, 17, 30, 0);
        var batchId = Guid.NewGuid();
        await RunLeaveAsync(batchId, HourlyLeave(Head("L-WECOM", "u001", WeComApprovalStatus.Approved), start, end));
        var employeeId = (await FindLeaveAsync("L-WECOM"))!.EmployeeId;

        var correctionId = Guid.NewGuid();
        var manualNo = AttendanceConsts.ManualExternalRecordPrefix + "ABCDEF123456";
        await WithUnitOfWorkAsync(async () =>
        {
            var manual = new LeaveRequest(Guid.NewGuid(), null, employeeId, manualNo, null)
                .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, new DateOnly(2026, 8, 7), new DateOnly(2026, 8, 7), null, null, start, end, "8小时", 8, DurationUnit.Hours);
            manual.LinkCorrection(correctionId);
            await GetRequiredService<ILeaveRequestRepository>().InsertAsync(manual);
        });

        // 同一天的企微行再导一遍：按外部编号匹配，碰不到手工单
        await RunLeaveAsync(batchId, HourlyLeave(Head("L-WECOM", "u001", WeComApprovalStatus.RevokedAfterApproval, new DateTime(2026, 8, 8, 10, 0, 0)), start, end));
        (await FindLeaveAsync(manualNo))!.Status.ShouldBe(ImportedRequestStatus.Approved);

        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().DeleteByBatchAsync(batchId));

        (await FindLeaveAsync("L-WECOM")).ShouldBeNull();
        var survivor = await FindLeaveAsync(manualNo);
        survivor.ShouldNotBeNull();
        survivor!.CorrectionId.ShouldBe(correctionId);
    }
}
