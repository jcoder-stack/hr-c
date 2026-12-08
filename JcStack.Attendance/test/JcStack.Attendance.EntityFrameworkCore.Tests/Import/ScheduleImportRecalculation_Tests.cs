using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import.Formats;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Content;
using Xunit;

namespace JcStack.Attendance.Import;

public abstract class ScheduleImportRecalculationTestBase : AttendanceEntityFrameworkCoreTestBase
{
    protected const string Account = "E001";
    // 测试时钟固定在 2026-01-15，重算只算到今天，所以取今天之前的一天
    protected static readonly DateOnly Day = new(2026, 1, 5);

    protected async Task<Guid> SeedAsync()
    {
        await GetRequiredService<IShiftAppService>().CreateAsync(new CreateUpdateShiftDto
        {
            Code = "DAY", Name = "白班", Type = ShiftType.Fixed,
            Segments = { new() { Index = 0, Start = TimeSpan.FromHours(8), End = TimeSpan.FromHours(17.5) } },
            LunchStart = TimeSpan.FromHours(12), LunchEnd = TimeSpan.FromHours(13.5)
        });
        var employee = new Employee(Guid.NewGuid(), null, Account);
        employee.AddOrUpdateExternalId(Guid.NewGuid(), ExternalIdProvider.WeCom, Account);
        await WithUnitOfWorkAsync(() => GetRequiredService<IEmployeeRepository>().InsertAsync(employee, autoSave: true));
        return employee.Id;
    }

    protected static ImportFileInput ScheduleUpload() => new()
    {
        Kind = ImportKind.Schedule,
        File = new RemoteStreamContent(TemplateWorkbook.Build(ScheduleTemplateFormat.Sheet, new Dictionary<string, object?>
        {
            [ScheduleTemplateFormat.ColAccount] = Account,
            [ScheduleTemplateFormat.ColFrom] = Day.ToString("yyyy-MM-dd"),
            [ScheduleTemplateFormat.ColTo] = Day.ToString("yyyy-MM-dd"),
            [ScheduleTemplateFormat.ColShift] = "DAY"
        }), "schedule.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")
    };
}

public class ScheduleImportRecalculation_Tests : ScheduleImportRecalculationTestBase
{
    [Fact]
    public async Task Importing_And_Rolling_Back_A_Schedule_File_Recalculates_The_People_In_It()
    {
        var employeeId = await SeedAsync();
        var service = GetRequiredService<IImportAppService>();

        using (var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting())
        {
            var imported = await service.ImportAsync(ScheduleUpload());
            imported.RecalculatingEmployees.ShouldBe(1);
            var job = capture.Captured.OfType<RecalculateAfterCorrectionArgs>().ShouldHaveSingleItem();
            (job.EmployeeId, job.From, job.To).ShouldBe((employeeId, Day, Day));

            capture.Captured.Clear();
            var rolledBack = await service.RollbackAsync(imported.Id);
            rolledBack.RecalculatingEmployees.ShouldBe(1);
            capture.Captured.OfType<RecalculateAfterCorrectionArgs>().ShouldHaveSingleItem().EmployeeId.ShouldBe(employeeId);
        }
    }

    [Fact]
    public async Task A_Dry_Run_Recalculates_Nobody()
    {
        await SeedAsync();
        var input = ScheduleUpload();
        input.DryRun = true;
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();

        var dto = await GetRequiredService<IImportAppService>().ImportAsync(input);

        dto.RecalculatingEmployees.ShouldBeNull();
        capture.Captured.OfType<RecalculateAfterCorrectionArgs>().ShouldBeEmpty();
    }
}

public class ScheduleImportRecalculation_WithoutRecalculate_Tests : ScheduleImportRecalculationTestBase
{
    protected override void AfterAddApplication(IServiceCollection services)
    {
        var checker = Substitute.For<IPermissionChecker>();
        checker.IsGrantedAsync(Arg.Any<string>()).Returns(ci => ci.Arg<string>() != AttendancePermissions.Calculation.Recalculate);
        services.Replace(ServiceDescriptor.Singleton(checker));
    }

    [Fact]
    public async Task Without_The_Recalculate_Permission_The_Schedule_Is_Imported_But_Nobody_Is_Recalculated()
    {
        await SeedAsync();
        using var capture = ImmediateBackgroundJobManager.CaptureWithoutExecuting();

        var dto = await GetRequiredService<IImportAppService>().ImportAsync(ScheduleUpload());

        dto.Status.ShouldBe(ImportBatchStatus.Imported);
        dto.RecalculationNotPermitted.ShouldBeTrue();
        dto.RecalculatingEmployees.ShouldBeNull();
        capture.Captured.OfType<RecalculateAfterCorrectionArgs>().ShouldBeEmpty();
    }
}
