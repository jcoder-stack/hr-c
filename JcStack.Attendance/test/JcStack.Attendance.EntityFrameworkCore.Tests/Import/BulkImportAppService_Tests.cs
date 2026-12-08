using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Permissions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Content;
using Xunit;

namespace JcStack.Attendance.Import;

public class BulkImportAppService_Tests : AttendanceEntityFrameworkCoreTestBase
{
    private readonly IBulkImportAppService _service;

    public BulkImportAppService_Tests() => _service = GetRequiredService<IBulkImportAppService>();

    internal static IRemoteStreamContent Upload(string fixture)
        => new RemoteStreamContent(File.OpenRead(FixturePaths.WeCom(fixture)), fixture, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");

    [Fact]
    public async Task Create_Returns_A_Previewing_Task_And_Detail_Lists_Files_After_Preview()
    {
        BulkImportTaskDto created;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            created = await _service.CreateAsync(new CreateBulkImportInput { Files = new List<IRemoteStreamContent> { Upload("leave.xlsx"), Upload("roster.xlsx") } });
        created.Status.ShouldBe(BulkImportStatus.Previewing);

        await GetRequiredService<BulkImportRunner>().AdvanceAsync(created.Id);
        var detail = await _service.GetAsync(created.Id);

        detail.Status.ShouldBe(BulkImportStatus.AwaitingConfirmation);
        detail.Files.Select(f => f.Recognition).ShouldBe(new FileRecognition?[] { FileRecognition.Recognized, FileRecognition.RetiredKind });
        detail.Files[0].Items.Single().Kind.ShouldBe(ImportKind.Leave);
        detail.Blockers.ShouldContain(BulkImportBlocker.RosterNeverImported);
        // 测试时钟在 2026-01-15，请假 fixture 在 2026-08：预估里有这一期，且是「尚未开始」
        detail.EstimatedPeriods.ShouldContain(p => p.PeriodCode == "2026-08" && p.Skip == BulkImportPeriodSkip.NotStarted);
        (await _service.GetActiveAsync())!.Id.ShouldBe(created.Id);
    }

    [Fact]
    public async Task Omitted_Selection_Defaults_To_The_Month_Period_But_An_Explicit_Empty_One_Stays_Empty()
    {
        BulkImportTaskDto omitted;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            omitted = await _service.CreateAsync(new CreateBulkImportInput { Files = new List<IRemoteStreamContent> { Upload("leave.xlsx") }, Month = new DateOnly(2026, 9, 15) });
        omitted.RecalculatePeriods.ShouldBe(new[] { "2026-09" });
        await _service.DiscardAsync(omitted.Id);

        BulkImportTaskDto empty;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            empty = await _service.CreateAsync(new CreateBulkImportInput
            {
                Files = new List<IRemoteStreamContent> { Upload("leave.xlsx") }, Month = new DateOnly(2026, 9, 15), RecalculatePeriods = new List<string>()
            });
        empty.RecalculatePeriods.ShouldBeEmpty();
    }

    [Fact]
    public async Task Omitted_Selection_Without_A_Month_Recalculates_Nothing()
    {
        BulkImportTaskDto created;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            created = await _service.CreateAsync(new CreateBulkImportInput { Files = new List<IRemoteStreamContent> { Upload("leave.xlsx") } });

        created.RecalculatePeriods.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_Oversized_Request_Is_A_Business_Error()
    {
        // 4 个刚好不超单文件上限的文件，合计超过单次上限
        var files = Enumerable.Range(0, 4).Select(_ => (IRemoteStreamContent)new RemoteStreamContent(new MemoryStream(new byte[AttendanceConsts.MaxImportFileBytes - 1]), "b.xlsx")).ToList();

        var ex = await Should.ThrowAsync<BusinessException>(() => _service.CreateAsync(new CreateBulkImportInput { Files = files }));
        ex.Code.ShouldBe(AttendanceErrorCodes.BulkImportTooLarge);
    }

    [Fact]
    public async Task Detail_Shows_Pending_Accounts_And_Batch_Level_Warnings_Of_The_Formal_Batch()
    {
        BulkImportTaskDto created;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            created = await _service.CreateAsync(new CreateBulkImportInput { Files = new List<IRemoteStreamContent> { Upload("leave.xlsx") } });
        await GetRequiredService<BulkImportRunner>().AdvanceAsync(created.Id);

        var batchId = Guid.NewGuid();
        var tasks = GetRequiredService<IBulkImportTaskRepository>();
        var pending = GetRequiredService<IPendingAccountRowRepository>();
        var batches = GetRequiredService<IImportBatchRepository>();
        await WithUnitOfWorkAsync(async () =>
        {
            var task = await tasks.GetAsync(created.Id);
            task.Start(Array.Empty<BulkImportBlocker>());
            task.BeginItem(task.Items.Single().Id, batchId);
            await tasks.UpdateAsync(task);
            await batches.InsertAsync(new ImportBatch(batchId, null, ImportKind.Leave, "leave.xlsx", dryRun: false)
                .AddRow(Guid.NewGuid(), 4, ImportRowOutcome.Failed, null, "yance8", "坏行")
                .AddRow(Guid.NewGuid(), 0, ImportRowOutcome.Warning, null, null, "时区提示")
                .Complete(2, 1, 0, 0, 0, 1, null, null), autoSave: true);
            PendingAccountRow Row(string account, string key, string payload) => new(Guid.NewGuid(), null, batchId, ImportKind.Punch, account, key, new DateOnly(2026, 8, 3), payload);
            await pending.InsertAsync(Row("yance8", "k1", "{}"));
            await pending.InsertAsync(Row("yance8", "k2", "{}"));
            await pending.InsertAsync(Row("yance7", "k3", "{\"t\":\"snapshot\",\"v\":{}}"));
        });

        var detail = await _service.GetAsync(created.Id);

        detail.PendingAccountCount.ShouldBe(1);
        detail.PendingRowCount.ShouldBe(2);
        var batch = detail.Files.Single().Items.Single().Batch!;
        batch.Created.ShouldBe(1);
        batch.Rows.Select(r => r.Message).ShouldBe(new[] { "时区提示" });
    }

}

public class BulkImportAppService_WithoutRecalculate_Tests : AttendanceEntityFrameworkCoreTestBase
{
    protected override void AfterAddApplication(IServiceCollection services)
    {
        var checker = Substitute.For<IPermissionChecker>();
        checker.IsGrantedAsync(Arg.Any<string>()).Returns(ci => ci.Arg<string>() != AttendancePermissions.Calculation.Recalculate);
        services.Replace(ServiceDescriptor.Singleton(checker));
    }

    [Fact]
    public async Task Without_The_Recalculate_Permission_Periods_Cannot_Be_Selected_And_An_Omitted_Selection_Imports_Only()
    {
        var service = GetRequiredService<IBulkImportAppService>();
        await Should.ThrowAsync<AbpAuthorizationException>(() => service.CreateAsync(new CreateBulkImportInput
        {
            Files = new List<IRemoteStreamContent> { BulkImportAppService_Tests.Upload("leave.xlsx") }, RecalculatePeriods = new List<string> { "2026-08" }
        }));

        BulkImportTaskDto created;
        using (ImmediateBackgroundJobManager.CaptureWithoutExecuting())
            created = await service.CreateAsync(new CreateBulkImportInput
            {
                Files = new List<IRemoteStreamContent> { BulkImportAppService_Tests.Upload("leave.xlsx") }, Month = new DateOnly(2026, 9, 1)
            });

        created.RecalculatePeriods.ShouldBeEmpty();
    }
}
