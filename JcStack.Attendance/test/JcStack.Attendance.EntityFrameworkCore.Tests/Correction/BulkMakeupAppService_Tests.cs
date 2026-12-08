using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Settlement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MiniExcelLibs;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Content;
using Xunit;

namespace JcStack.Attendance.Correction;

/// <summary>批量补卡用例共用的造数与读写文件，没有用例。</summary>
public abstract class BulkMakeupTestBase : CorrectionTestBase
{
    protected const string Code = "2025-12";
    protected static readonly Guid A = AttendanceTestData.EmployeeAId;
    protected static readonly Guid B = AttendanceTestData.EmployeeBId;

    protected IBulkMakeupAppService Service => GetRequiredService<IBulkMakeupAppService>();

    protected static async Task<List<IDictionary<string, object?>>> ReadAsync(IRemoteStreamContent file)
    {
        using var buffer = new MemoryStream();
        await file.GetStream().CopyToAsync(buffer);
        buffer.Position = 0;
        return MiniExcel.Query(buffer, useHeaderRow: true, sheetName: "批量补卡", excelType: ExcelType.XLSX)
            .Select(r => (IDictionary<string, object?>)new Dictionary<string, object?>((IDictionary<string, object?>)r)).ToList();
    }

    protected static BulkMakeupFileInput File(IEnumerable<IDictionary<string, object?>> rows)
    {
        var stream = new MemoryStream();
        MiniExcel.SaveAs(stream, rows.Select(r => r.ToDictionary(kv => kv.Key, kv => kv.Value)).ToList(), sheetName: "批量补卡", excelType: ExcelType.XLSX);
        stream.Position = 0;
        return new BulkMakeupFileInput { File = new RemoteStreamContent(stream, "bulk-makeup-2025-12.xlsx") };
    }
}

public class BulkMakeupAppService_Tests : BulkMakeupTestBase
{
    [Fact]
    public async Task Export_fill_preview_and_import_creates_makeup_corrections_with_one_recalculation_per_person()
    {
        await SeedGroupAsync(A);
        await SeedGroupAsync(B);
        DateOnly wed = new(2025, 12, 3), thu = new(2025, 12, 4), fri = new(2025, 12, 5);
        await PunchAsync(A, wed, "08:00");
        await PunchAsync(A, thu, "17:30");
        await PunchAsync(A, fri, "08:00");
        // 请假中途离岗：缺的下班卡可能是忘打离岗卡，表里要让 HR 看到这张单
        await GetRequiredService<IRequestPolicyAppService>().CreateAsync(new CreateUpdateRequestPolicyDto { Kind = RequestKind.Leave, LeaveType = LeaveType.Personal });
        await WithUnitOfWorkAsync(() => GetRequiredService<ILeaveRequestRepository>().InsertAsync(new LeaveRequest(Guid.NewGuid(), null, A, "WC-LEAVE", null)
            .SetDetails(LeaveType.Personal, null, RequestGranularity.Hourly, wed, wed, null, null, Utc(wed, "10:00"), Utc(wed, "11:00"), "1小时", 1m, DurationUnit.Hours)));
        await GetRequiredService<IPeriodAppService>().RecalculateAsync(Code, new RecalculatePeriodInput());

        var summary = await Service.GetSummaryAsync(Code);
        summary.NoAccountPeople.ShouldBe(1);
        summary.Categories.Single(c => c.Category == BulkMakeupCategory.MissingCheckOut).Days.ShouldBe(2);
        summary.Categories.Single(c => c.Category == BulkMakeupCategory.MissingCheckIn).Days.ShouldBe(1);

        var rows = await ReadAsync(await Service.ExportAsync(Code, new BulkMakeupExportInput { Categories = new() { BulkMakeupCategory.MissingCheckIn, BulkMakeupCategory.MissingCheckOut } }));
        rows.Select(r => r["日期"]).ShouldBe(new object?[] { "2025-12-03", "2025-12-04", "2025-12-05" });
        rows.ShouldAllBe(r => (string?)r["企微账号"] == AttendanceTestData.EmployeeAWeComId);
        rows[0]["第1段上班"].ShouldBe("已打 08:00");
        rows[0]["第1段下班"].ShouldBeNull();
        rows.Select(r => r["请假外出出差"]).ShouldBe(new object?[] { "事假 10:00–11:00", "—", "—" });

        void Fill(int index, string column, string time)
        {
            rows[index][column] = time;
            rows[index]["计入补卡次数"] = "是";
            rows[index]["备注"] = "忘打卡，班组长确认";
        }
        Fill(0, "第1段下班", "17:35");
        Fill(1, "第1段上班", "08:05");
        // 这个人这一分钟已有卡
        Fill(2, "第1段下班", "08:00");

        rows[1]["第1段上班"] = "8点05";
        (await Should.ThrowAsync<BusinessException>(() => Service.ImportAsync(Code, File(rows)))).Code.ShouldBe(AttendanceErrorCodes.BulkMakeupHasErrors);
        rows[1]["第1段上班"] = "08:05";

        var preview = await Service.PreviewAsync(Code, File(rows));
        preview.Errors.ShouldBeEmpty();
        (preview.Cards, preview.People, preview.Days).ShouldBe((2, 1, 2));
        preview.Skipped.ShouldHaveSingleItem().Reason.ShouldBe(BulkMakeupSkipReason.SameMinute);

        using (var capture = Calculation.ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            (await Service.ImportAsync(Code, File(rows))).Cards.ShouldBe(2);
            var job = capture.Captured.OfType<RecalculateAfterCorrectionArgs>().ShouldHaveSingleItem();
            (job.EmployeeId, job.From, job.To).ShouldBe((A, wed.AddDays(-1), thu.AddDays(1)));
        }

        var corrections = (await GetRequiredService<ICorrectionRepository>().GetListByEmployeeAsync(A, PeriodFrom, PeriodTo, activeOnly: true))
            .Where(c => c.Kind == CorrectionKind.AddPunch).ToList();
        corrections.Select(c => (c.DateFrom, ((AddPunchPayload)c.ReadPayload()).PunchAtUtc, ((AddPunchPayload)c.ReadPayload()).CountAsMakeup, c.Reason))
            .OrderBy(c => c.DateFrom)
            .ShouldBe(new[] { (wed, Utc(wed, "17:35"), true, "忘打卡，班组长确认"), (thu, Utc(thu, "08:05"), true, "忘打卡，班组长确认") });
        corrections.ShouldAllBe(c => c.DerivedPunchId != null);
    }

    [Fact]
    public async Task Entries_without_a_file_go_through_the_same_judgement_and_create_makeup_corrections()
    {
        await SeedGroupAsync(A);
        DateOnly wed = new(2025, 12, 3);
        await PunchAsync(A, wed, "08:00");
        await GetRequiredService<IPeriodAppService>().RecalculateAsync(Code, new RecalculatePeriodInput());

        BulkMakeupEntriesInput Input(string checkIn) => new()
        {
            Entries = new()
            {
                new BulkMakeupEntryDto
                {
                    WeComAccount = AttendanceTestData.EmployeeAWeComId, Date = wed, Remark = "企微丢失卡",
                    Cards = new() { new BulkMakeupEntryCardDto { Side = Request.PunchType.CheckIn, Time = checkIn }, new BulkMakeupEntryCardDto { Side = Request.PunchType.CheckOut, Time = "17:35" } }
                }
            }
        };

        var preview = await Service.PreviewEntriesAsync(Code, Input("08:00"));
        preview.Errors.ShouldBeEmpty();
        preview.Cards.ShouldBe(1);
        preview.Skipped.ShouldHaveSingleItem().Reason.ShouldBe(BulkMakeupSkipReason.AlreadyPunched);

        (await Should.ThrowAsync<BusinessException>(() => Service.ImportEntriesAsync(Code, Input("8点")))).Code.ShouldBe(AttendanceErrorCodes.BulkMakeupHasErrors);

        (await Service.ImportEntriesAsync(Code, Input("08:00"))).Cards.ShouldBe(1);
        var payload = (AddPunchPayload)(await GetRequiredService<ICorrectionRepository>().GetListByEmployeeAsync(A, PeriodFrom, PeriodTo, activeOnly: true))
            .Single(c => c.Kind == CorrectionKind.AddPunch).ReadPayload();
        (payload.PunchAtUtc, payload.Side, payload.CountAsMakeup).ShouldBe((Utc(wed, "17:35"), Request.PunchType.CheckOut, false));
    }
}

public class BulkMakeupAppService_WithoutCorrectionPermission_Tests : BulkMakeupTestBase
{
    protected override void AfterAddApplication(IServiceCollection services)
    {
        base.AfterAddApplication(services);
        var checker = Substitute.For<IPermissionChecker>();
        checker.IsGrantedAsync(Arg.Any<string>()).Returns(ci => ci.Arg<string>() != AttendancePermissions.Corrections.Create);
        checker.IsGrantedAsync(Arg.Any<ClaimsPrincipal?>(), Arg.Any<string>()).Returns(ci => ci.ArgAt<string>(1) != AttendancePermissions.Corrections.Create);
        services.Replace(ServiceDescriptor.Singleton(checker));
        // 测试底座默认放行一切授权；这里换回真实的授权链，[Authorize] 才会真正检查权限
        services.Replace(ServiceDescriptor.Transient<IMethodInvocationAuthorizationService, MethodInvocationAuthorizationService>());
        services.Replace(ServiceDescriptor.Transient<IAbpAuthorizationService, AbpAuthorizationService>());
        services.Replace(ServiceDescriptor.Transient<IAuthorizationService, AbpAuthorizationService>());
    }

    [Fact]
    public async Task Exporting_needs_only_calculation_but_preview_and_import_need_correction_create()
    {
        await WithUnitOfWorkAsync(() => GetRequiredService<IAttendancePeriodRepository>().InsertAsync(new AttendancePeriod(Guid.NewGuid(), null, Code, PeriodFrom, PeriodTo)));
        var rows = await ReadAsync(await Service.ExportAsync(Code, new BulkMakeupExportInput()));

        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.PreviewAsync(Code, File(rows)));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.ImportAsync(Code, File(rows)));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.ImportEntriesAsync(Code, new BulkMakeupEntriesInput()));
    }
}
