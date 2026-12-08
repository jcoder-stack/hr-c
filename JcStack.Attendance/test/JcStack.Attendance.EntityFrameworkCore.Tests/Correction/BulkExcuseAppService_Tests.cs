using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Permissions;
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

/// <summary>批量豁免旷工用例共用的读写文件，没有用例。</summary>
public abstract class BulkExcuseTestBase : CorrectionTestBase
{
    protected const string Code = "2025-12";
    protected static readonly Guid A = AttendanceTestData.EmployeeAId;
    protected static readonly Guid B = AttendanceTestData.EmployeeBId;

    protected IBulkExcuseAppService Service => GetRequiredService<IBulkExcuseAppService>();

    protected static async Task<List<IDictionary<string, object?>>> ReadAsync(IRemoteStreamContent file)
    {
        using var buffer = new MemoryStream();
        await file.GetStream().CopyToAsync(buffer);
        buffer.Position = 0;
        return MiniExcel.Query(buffer, useHeaderRow: true, sheetName: "批量豁免旷工", excelType: ExcelType.XLSX)
            .Select(r => (IDictionary<string, object?>)new Dictionary<string, object?>((IDictionary<string, object?>)r)).ToList();
    }

    protected static BulkExcuseFileInput File(IEnumerable<IDictionary<string, object?>> rows)
    {
        var stream = new MemoryStream();
        MiniExcel.SaveAs(stream, rows.Select(r => r.ToDictionary(kv => kv.Key, kv => kv.Value)).ToList(), sheetName: "批量豁免旷工", excelType: ExcelType.XLSX);
        stream.Position = 0;
        return new BulkExcuseFileInput { File = new RemoteStreamContent(stream, "bulk-excuse-2025-12.xlsx") };
    }
}

public class BulkExcuseAppService_Tests : BulkExcuseTestBase
{
    [Fact]
    public async Task Export_confirm_preview_and_import_excuse_absence_with_one_recalculation_per_person_and_credit_work_hours()
    {
        await SeedGroupAsync(A);
        await SeedGroupAsync(B);
        DateOnly mon = new(2025, 12, 1), wed = new(2025, 12, 3), thu = new(2025, 12, 4), fri = new(2025, 12, 5);
        await PunchAsync(A, fri, "08:00");
        await PunchAsync(A, fri, "17:30");
        var periods = GetRequiredService<IPeriodAppService>();
        await periods.RecalculateAsync(Code, new RecalculatePeriodInput());

        var summary = await Service.GetSummaryAsync(Code);
        summary.NoAccountPeople.ShouldBe(1);
        summary.People.ShouldBe(1);

        var rows = await ReadAsync(await Service.ExportAsync(Code, new BulkExcuseExportInput()));
        rows.Count.ShouldBe(summary.Days);
        rows.ShouldAllBe(r => (string?)r["企微账号"] == AttendanceTestData.EmployeeAWeComId);
        rows.ShouldNotContain(r => (string?)r["日期"] == "2025-12-05");
        var wedRow = rows.Single(r => (string?)r["日期"] == "2025-12-03");
        (wedRow["旷工"], wedRow["打卡"], wedRow["现在工时"], wedRow["豁免后工时"]).ShouldBe(("8 小时", "无", "0", "8 小时"));

        void Confirm(DateOnly date, string confirm = "是")
        {
            var row = rows.Single(r => (string?)r["日期"] == date.ToString("yyyy-MM-dd"));
            row["确认豁免"] = confirm;
            row["备注"] = "班组长确认在岗";
        }
        Confirm(mon);
        Confirm(wed);
        Confirm(thu, "好");
        (await Should.ThrowAsync<BusinessException>(() => Service.ImportAsync(Code, File(rows)))).Code.ShouldBe(AttendanceErrorCodes.BulkExcuseHasErrors);
        Confirm(thu);

        // 导出后周四补齐了卡，这天已不旷工
        await PunchAsync(A, thu, "08:00");
        await PunchAsync(A, thu, "17:30");
        await periods.RecalculateAsync(Code, new RecalculatePeriodInput());

        var preview = await Service.PreviewAsync(Code, File(rows));
        preview.Errors.ShouldBeEmpty();
        (preview.Days, preview.People).ShouldBe((2, 1));
        preview.Skipped.ShouldHaveSingleItem().Reason.ShouldBe(BulkExcuseSkipReason.NoLongerAbsent);

        using (var capture = Calculation.ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            (await Service.ImportAsync(Code, File(rows))).Days.ShouldBe(2);
            var job = capture.Captured.OfType<RecalculateAfterCorrectionArgs>().ShouldHaveSingleItem();
            (job.EmployeeId, job.From, job.To).ShouldBe((A, mon, wed));
        }

        var corrections = (await GetRequiredService<ICorrectionRepository>().GetListByEmployeeAsync(A, PeriodFrom, PeriodTo, activeOnly: true))
            .Where(c => c.Kind == CorrectionKind.ExcuseDay).ToList();
        corrections.Select(c => (c.DateFrom, c.DateTo, ((ExcuseDayPayload)c.ReadPayload()).ExcusedFlags, c.Reason)).OrderBy(c => c.DateFrom)
            .ShouldBe(new[] { (mon, mon, AttendanceIssueFlags.Absent, "班组长确认在岗"), (wed, wed, AttendanceIssueFlags.Absent, "班组长确认在岗") });

        await periods.RecalculateAsync(Code, new RecalculatePeriodInput());
        var day = await WithUnitOfWorkAsync(() => GetRequiredService<IAttendanceDayRepository>().FindAsync(A, wed));
        (day!.Figures.AbsentMinutes, day.Figures.TotalWorkMinutes).ShouldBe((0, 480));
    }
}

public class BulkExcuseAppService_WithoutCorrectionPermission_Tests : BulkExcuseTestBase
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
        var rows = await ReadAsync(await Service.ExportAsync(Code, new BulkExcuseExportInput()));

        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.PreviewAsync(Code, File(rows)));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.ImportAsync(Code, File(rows)));
    }
}
