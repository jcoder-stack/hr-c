using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Directory;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Localization;
using Volo.Abp.SettingManagement;
using Xunit;

namespace JcStack.Attendance.Sync;

public abstract class WeComEmployeeSyncAppServiceTestBase : AttendanceEntityFrameworkCoreTestBase
{
    // 测试时钟停在 2026-01-15 00:00Z（上海 08:00）
    protected const string AccountA = AttendanceTestData.EmployeeAWeComId;
    protected static readonly DateTime Now = new(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>测试时钟每读一次前进 1 毫秒，「当前时刻」只能按接近比较。</summary>
    protected static bool IsNow(DateTime t) => t >= Now && t < Now.AddSeconds(10);

    protected readonly IWeComEmployeeSyncAppService Service;
    protected readonly IWeComClient Client;

    protected WeComEmployeeSyncAppServiceTestBase()
    {
        Service = GetRequiredService<IWeComEmployeeSyncAppService>();
        Client = GetRequiredService<IWeComClient>();
    }

    protected async Task ConfigureAsync(string syncFrom = "2026-01-01")
    {
        var settings = GetRequiredService<ISettingManager>();
        await settings.SetGlobalAsync(AttendanceSettings.WeComCorpId, "corp");
        await settings.SetGlobalAsync(AttendanceSettings.WeComAppSecret, "secret");
        await settings.SetGlobalAsync(AttendanceSettings.WeComSyncFrom, syncFrom);
        Client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>()).Returns(new List<WeComMember> { new(AccountA, AccountA) });
        Client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch>());
        Client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(WeComDayRuleStubs.EveryDay);
        Client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new List<string>());
        await WithUnitOfWorkAsync(() => GetRequiredService<PeriodManager>().EnsurePeriodsAsync());
    }

    /// <summary>周一到周五 08:00–17:30 的固定班，给员工 A 从 2026-01-01 起排上。</summary>
    protected Task AssignShiftAsync() => WithUnitOfWorkAsync(async () =>
    {
        var shift = Shift.CreateFixed(Guid.NewGuid(), null, "S1", "S", new[] { new CheckInSegment(0, TimeSpan.FromHours(8), TimeSpan.FromHours(17.5)) }, 0, 0);
        var group = new AttendanceGroup(Guid.NewGuid(), null, "G1", "G", WorkPattern.Weekly(shift.Id, new[] { DayOfWeek.Saturday, DayOfWeek.Sunday }),
            new[] { new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null), new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 1m, 30, RoundingMode.Down, null) });
        await GetRequiredService<IShiftRepository>().InsertAsync(shift);
        await GetRequiredService<IAttendanceGroupRepository>().InsertAsync(group);
        await GetRequiredService<IEmployeeAssignmentRepository>().InsertAsync(new EmployeeAssignment(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null));
    });

    protected Task<SyncRun?> LatestRunAsync() => WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().FindLatestAsync(SyncSource.WeComAttendance, null, null));
}

public class WeComEmployeeSyncAppServiceTests : WeComEmployeeSyncAppServiceTestBase
{
    [Fact]
    public async Task Sync_MainFlow_ReturnsCounts()
    {
        await ConfigureAsync();
        await AssignShiftAsync();
        Client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch> { new(AccountA, 1, "白班", "上班打卡", "", new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc)) });

        var result = await Service.SyncAsync(AttendanceTestData.EmployeeAId, "2026-01");

        result.PunchesCreated.ShouldBe(1);
        result.RecalculationStarted.ShouldBeTrue();
        result.Notices.ShouldBeEmpty();
        result.RunId.ShouldBe((await LatestRunAsync())!.Id);
        // 周期被今天截断：后面的日子还没发生，打卡终点就是当前时刻
        await Client.Received(1).GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Is<IReadOnlyList<string>>(a => a.SequenceEqual(new[] { AccountA })), Arg.Any<DateTime>(), Arg.Is<DateTime>(t => IsNow(t)), Arg.Any<CancellationToken>());
        var recalculation = (await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().GetListAsync())).ShouldHaveSingleItem();
        (recalculation.DateFrom, recalculation.DateTo).ShouldBe((new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 15)));
    }

    [Fact]
    public async Task Sync_ChosenDays_PullsAndRecalculatesOnlyThoseDays()
    {
        await ConfigureAsync();
        await AssignShiftAsync();
        Client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch> { new(AccountA, 1, "白班", "上班打卡", "", new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc)) });

        await Service.SyncAsync(AttendanceTestData.EmployeeAId, "2026-01", new DateOnly(2026, 1, 6), new DateOnly(2026, 1, 7));

        // 上海 1/6 零点到 1/8 零点
        await Client.Received(1).GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(),
            new DateTime(2026, 1, 5, 16, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 7, 16, 0, 0, DateTimeKind.Utc), Arg.Any<CancellationToken>());
        var recalculation = (await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().GetListAsync())).ShouldHaveSingleItem();
        (recalculation.DateFrom, recalculation.DateTo).ShouldBe((new DateOnly(2026, 1, 6), new DateOnly(2026, 1, 7)));
    }

    [Fact]
    public async Task Sync_RecalculationBusy_DataKeptAndNoticeReturned()
    {
        await ConfigureAsync();
        await AssignShiftAsync();
        var busy = new RecalculationRun(Guid.NewGuid(), null, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 15), new[] { AttendanceTestData.EmployeeBId }, 5);
        await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().InsertAsync(busy));

        var result = await Service.SyncAsync(AttendanceTestData.EmployeeAId, "2026-01");

        result.RecalculationStarted.ShouldBeFalse();
        result.Notices.ShouldHaveSingleItem().ShouldContain("再点一次同步");
        (await LatestRunAsync())!.Status.ShouldBe(SyncRunStatus.PartiallySucceeded);
    }

    [Fact]
    public async Task State_FlagsPendingRecalculation_UntilTheNextSyncRecalculates()
    {
        await ConfigureAsync();
        await AssignShiftAsync();
        var from = new DateOnly(2026, 1, 1);
        var to = new DateOnly(2026, 1, 15);
        await WithUnitOfWorkAsync(() => GetRequiredService<RecalculationRunManager>().StartAsync(from, to, new[] { AttendanceTestData.EmployeeAId }));
        (await Service.GetStateAsync(AttendanceTestData.EmployeeAId, "2026-01")).RecalculationPending.ShouldBeFalse();
        var busy = new RecalculationRun(Guid.NewGuid(), null, from, to, new[] { AttendanceTestData.EmployeeBId }, 5);
        await WithUnitOfWorkAsync(() => GetRequiredService<IRecalculationRunRepository>().InsertAsync(busy));

        var skipped = await Service.SyncAsync(AttendanceTestData.EmployeeAId, "2026-01");

        skipped.RecalculationStarted.ShouldBeFalse();
        skipped.Notices.ShouldHaveSingleItem().ShouldContain("再点一次同步");
        (await Service.GetStateAsync(AttendanceTestData.EmployeeAId, "2026-01")).RecalculationPending.ShouldBeTrue();

        await WithUnitOfWorkAsync(async () =>
        {
            var repository = GetRequiredService<IRecalculationRunRepository>();
            var run = await repository.GetAsync(busy.Id);
            run.Abandon("test", Now);
            await repository.UpdateAsync(run);
        });
        (await Service.SyncAsync(AttendanceTestData.EmployeeAId, "2026-01")).RecalculationStarted.ShouldBeTrue();

        (await Service.GetStateAsync(AttendanceTestData.EmployeeAId, "2026-01")).RecalculationPending.ShouldBeFalse();
    }

    [Fact]
    public async Task Sync_ClosedPeriod_Rejected()
    {
        await ConfigureAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            var periods = GetRequiredService<IAttendancePeriodRepository>();
            var period = await periods.FindByCodeAsync("2026-01");
            period!.Close(null, Now, 480);
            await periods.UpdateAsync(period);
        });

        await Should.ThrowAsync<UserFriendlyException>(() => Service.SyncAsync(AttendanceTestData.EmployeeAId, "2026-01"));

        (await Service.GetStateAsync(AttendanceTestData.EmployeeAId, "2026-01")).Block.ShouldBe(EmployeeSyncBlock.PeriodClosed);
        await Client.DidNotReceiveWithAnyArgs().GetMembersAsync(default!, default);
        (await LatestRunAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task Sync_LeftEmployee_Rejected()
    {
        await ConfigureAsync();
        await WithUnitOfWorkAsync(async () =>
        {
            var employees = GetRequiredService<IEmployeeRepository>();
            var employee = await employees.GetAsync(AttendanceTestData.EmployeeAId, includeDetails: true);
            employee.Terminate(new DateOnly(2026, 1, 10));
            await employees.UpdateAsync(employee);
        });

        using var _ = CultureHelper.Use("zh-Hans");
        var ex = await Should.ThrowAsync<UserFriendlyException>(() => Service.SyncAsync(AttendanceTestData.EmployeeAId, "2026-01"));

        ex.Message.ShouldContain("请导入文件");
        (await Service.GetStateAsync(AttendanceTestData.EmployeeAId, "2026-01")).Block.ShouldBe(EmployeeSyncBlock.Left);
        await Client.DidNotReceiveWithAnyArgs().GetMembersAsync(default!, default);
    }

    [Fact]
    public async Task Sync_AlreadyRunning_FriendlyMessage()
    {
        await ConfigureAsync();
        await using var held = await GetRequiredService<IAbpDistributedLock>().TryAcquireAsync(WeComAttendanceSyncRunner.LockName(null));
        held.ShouldNotBeNull();

        var ex = await Should.ThrowAsync<BusinessException>(() => Service.SyncAsync(AttendanceTestData.EmployeeAId, "2026-01"));

        ex.Code.ShouldBe(AttendanceErrorCodes.SyncAlreadyRunning);
        await Client.DidNotReceiveWithAnyArgs().GetMembersAsync(default!, default);
    }

    [Fact]
    public async Task State_ReportsBlockRangeAndLastFileImport()
    {
        await WithUnitOfWorkAsync(() => GetRequiredService<PeriodManager>().EnsurePeriodsAsync());
        (await Service.GetStateAsync(AttendanceTestData.EmployeeAId, "2026-01")).Block.ShouldBe(EmployeeSyncBlock.NotConfigured);
        await ConfigureAsync("2026-01-05");
        await WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().InsertAsync(
            new ImportBatch(Guid.NewGuid(), null, ImportKind.Punch, "punch.xlsx", dryRun: false).Complete(1, 1, 0, 0, 0, 0, null, null)));

        var bound = await Service.GetStateAsync(AttendanceTestData.EmployeeAId, "2026-01");
        var unbound = await Service.GetStateAsync(AttendanceTestData.EmployeeBId, "2026-01");

        (bound.Block, bound.From, bound.To).ShouldBe((EmployeeSyncBlock.None, (DateOnly?)new DateOnly(2026, 1, 5), (DateOnly?)new DateOnly(2026, 1, 15)));
        IsNow(bound.LastFileImportAtUtc!.Value).ShouldBeTrue();
        unbound.Block.ShouldBe(EmployeeSyncBlock.NotBound);
        await Should.ThrowAsync<BusinessException>(() => Service.GetStateAsync(AttendanceTestData.EmployeeAId, "2099-01"));
    }

    [Theory]
    [InlineData("2026-01-01T01:00:00Z", "2026-01-01T01:00:00Z")] // 最后一天夜班次日 09:00 才下班：晚于次日零点
    [InlineData("2025-12-31T13:30:00Z", "2025-12-31T16:00:00Z")] // 白班窗口当晚就结束：窗口之后到零点的卡也要拉
    [InlineData(null, "2025-12-31T16:00:00Z")] // 没排班：周期结束日次日上海零点
    [InlineData("2026-02-01T00:00:00Z", "2026-01-15T00:00:00Z")] // 窗口结束在未来：不晚于现在
    public async Task Sync_PunchTo_IsLastDayWindowEnd(string? windowEnd, string expected)
    {
        await ConfigureAsync("2025-12-01");
        await WithUnitOfWorkAsync(async () =>
        {
            var schedules = GetRequiredService<IEmployeeDayScheduleRepository>();
            DateTime Utc(string text) => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            EmployeeDaySchedule Day(DateOnly date, DateTime start, DateTime end)
                => new(Guid.NewGuid(), null, AttendanceTestData.EmployeeAId, date, new ScheduleDecision(DayKind.ScheduledWorkday, Guid.NewGuid(), null, AssignmentSource.Manual, ScheduleDecidedBy.Pattern, start, end));
            await schedules.InsertAsync(Day(new DateOnly(2025, 12, 1), Utc("2025-11-30T20:00:00Z"), Utc("2025-12-01T10:00:00Z")));
            if (windowEnd != null) await schedules.InsertAsync(Day(new DateOnly(2025, 12, 31), Utc("2025-12-31T10:00:00Z"), Utc(windowEnd)));
        });
        await WithUnitOfWorkAsync(() => GetRequiredService<PeriodManager>().EnsurePeriodsAsync());

        await Service.SyncAsync(AttendanceTestData.EmployeeAId, "2025-12");

        // 窗口超过 30 天会分段拉取，终点只体现在最后一段
        var expectedUtc = DateTime.Parse(expected, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        var toUtcs = Client.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(IWeComClient.GetPunchesAsync)).Select(c => (DateTime)c.GetArguments()[3]!).ToList();
        (expected.StartsWith("2026-01-15") ? IsNow(toUtcs[^1]) : toUtcs[^1] == expectedUtc).ShouldBeTrue();
    }
}

public class WeComEmployeeSyncAppService_WithoutRunPermission_Tests : WeComEmployeeSyncAppServiceTestBase
{
    protected override void AfterAddApplication(IServiceCollection services)
    {
        var checker = Substitute.For<IPermissionChecker>();
        checker.IsGrantedAsync(Arg.Any<string>()).Returns(ci => ci.Arg<string>() != AttendancePermissions.Sync.Run);
        services.Replace(ServiceDescriptor.Singleton(checker));
        // 测试底座默认放行一切授权；这里换回真实的授权链，[Authorize] 才会真正检查权限
        services.Replace(ServiceDescriptor.Transient<IMethodInvocationAuthorizationService, MethodInvocationAuthorizationService>());
        services.Replace(ServiceDescriptor.Transient<IAbpAuthorizationService, AbpAuthorizationService>());
        services.Replace(ServiceDescriptor.Transient<IAuthorizationService, AbpAuthorizationService>());
    }

    [Fact]
    public async Task Sync_WithoutRunPermission_Denied()
    {
        await ConfigureAsync();

        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.SyncAsync(AttendanceTestData.EmployeeAId, "2026-01"));

        await Client.DidNotReceiveWithAnyArgs().GetMembersAsync(default!, default);
    }

    [Fact]
    public async Task State_WithoutRunPermission_Denied()
        => await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetStateAsync(AttendanceTestData.EmployeeAId, "2026-01"));
}
