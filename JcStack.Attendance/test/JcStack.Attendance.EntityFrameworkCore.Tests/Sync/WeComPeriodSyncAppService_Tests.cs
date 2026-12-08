using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import;
using JcStack.Attendance.Permissions;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Localization;
using Volo.Abp.SettingManagement;
using Xunit;

namespace JcStack.Attendance.Sync;

public abstract class WeComPeriodSyncAppServiceTestBase : AttendanceEntityFrameworkCoreTestBase
{
    // 测试时钟停在 2026-01-15 00:00Z（上海 08:00），2026-01 周期被今天截断
    protected static readonly DateTime Now = new(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);
    protected const string Code = "2026-01";

    protected readonly IWeComPeriodSyncAppService Service;
    protected readonly IWeComClient Client;
    protected readonly IBackgroundJobManager Jobs = Substitute.For<IBackgroundJobManager>();

    protected WeComPeriodSyncAppServiceTestBase()
    {
        Service = GetRequiredService<IWeComPeriodSyncAppService>();
        Client = GetRequiredService<IWeComClient>();
    }

    protected override void AfterAddApplication(IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton(Jobs));
        base.AfterAddApplication(services);
    }

    protected async Task ConfigureAsync(bool roster = true)
    {
        var settings = GetRequiredService<ISettingManager>();
        await settings.SetGlobalAsync(AttendanceSettings.WeComCorpId, "corp");
        await settings.SetGlobalAsync(AttendanceSettings.WeComAppSecret, "secret");
        await settings.SetGlobalAsync(AttendanceSettings.WeComSyncFrom, "2026-01-01");
        await settings.SetGlobalAsync(LocalizationSettingNames.DefaultLanguage, "zh-Hans");
        Client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComMember> { new(AttendanceTestData.EmployeeAWeComId, AttendanceTestData.EmployeeAName) });
        Client.GetPunchesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComPunch>());
        Client.GetDayRulesAsync(Arg.Any<WeComConnection>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .Returns(new List<WeComDayRule>());
        Client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new List<string>());
        await WithUnitOfWorkAsync(() => GetRequiredService<PeriodManager>().EnsurePeriodsAsync());
        if (roster)
            await WithUnitOfWorkAsync(() => GetRequiredService<IImportBatchRepository>().InsertAsync(
                new ImportBatch(Guid.NewGuid(), null, ImportKind.HrRoster, "roster.xlsx", dryRun: false)
                    .Complete(1, 1, 0, 0, 0, 0, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31))));
    }

    protected Task<List<SyncRun>> RunsAsync() => WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().GetListAsync(includeDetails: true));

    protected Task InsertRunAsync(SyncRun run) => WithUnitOfWorkAsync(() => GetRequiredService<ISyncRunRepository>().InsertAsync(run));

    protected Task ClosePeriodAsync() => WithUnitOfWorkAsync(async () =>
    {
        var periods = GetRequiredService<IAttendancePeriodRepository>();
        var period = await periods.FindByCodeAsync(Code);
        period!.Close(null, Now, 480);
        await periods.UpdateAsync(period);
    });
}

public class WeComPeriodSyncAppService_Tests : WeComPeriodSyncAppServiceTestBase
{
    private WeComPeriodSyncJob Job => GetRequiredService<WeComPeriodSyncJob>();

    private async Task<Guid> StartAsync() => (await Service.StartAsync(Code)).LastRun!.RunId;

    [Fact]
    public async Task Start_queues_a_run_and_returns_active()
    {
        await ConfigureAsync();

        var state = await Service.StartAsync(Code);

        state.Active.ShouldBeTrue();
        state.Block.ShouldBe(PeriodSyncBlock.None);
        (state.From, state.To).ShouldBe((new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 15)));
        var run = (await RunsAsync()).ShouldHaveSingleItem();
        run.Status.ShouldBe(SyncRunStatus.Queued);
        run.PeriodCode.ShouldBe(Code);
        state.LastRun!.RunId.ShouldBe(run.Id);
        await Jobs.Received(1).EnqueueAsync(Arg.Is<WeComPeriodSyncArgs>(a => a.RunId == run.Id && a.PeriodCode == Code),
            Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Start_while_active_is_refused()
    {
        await ConfigureAsync();
        await Service.StartAsync(Code);

        var ex = await Should.ThrowAsync<BusinessException>(() => Service.StartAsync(Code));

        ex.Code.ShouldBe(AttendanceErrorCodes.SyncAlreadyRunning);
        (await RunsAsync()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Start_without_the_months_roster_is_accepted()
    {
        await ConfigureAsync(roster: false);

        var state = await Service.StartAsync(Code);

        state.Block.ShouldBe(PeriodSyncBlock.None);
        (await RunsAsync()).ShouldHaveSingleItem().Status.ShouldBe(SyncRunStatus.Queued);
    }

    [Fact]
    public async Task Start_when_blocked_is_refused()
    {
        await ConfigureAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComSyncFrom, "");

        var ex = await Should.ThrowAsync<BusinessException>(() => Service.StartAsync(Code));

        ex.Code.ShouldBe(AttendanceErrorCodes.PeriodSyncBlocked);
        (await RunsAsync()).ShouldBeEmpty();
        (await Service.GetStateAsync(Code)).Block.ShouldBe(PeriodSyncBlock.NotConfigured);
    }

    [Fact]
    public async Task Queued_longer_than_30_minutes_does_not_block()
    {
        await ConfigureAsync();
        var stale = SyncRun.CreateQueued(Guid.NewGuid(), null, Code, null, Now.AddMinutes(-31));
        await InsertRunAsync(stale);
        var before = await Service.GetStateAsync(Code);
        before.Active.ShouldBeFalse();
        before.LastRun!.Status.ShouldBe(SyncRunStatus.Failed);

        var state = await Service.StartAsync(Code);

        state.Active.ShouldBeTrue();
        var runs = await RunsAsync();
        runs.Single(r => r.Id == stale.Id).Status.ShouldBe(SyncRunStatus.Failed);
        runs.Single(r => r.Id == state.LastRun!.RunId).Status.ShouldBe(SyncRunStatus.Queued);
    }

    [Fact]
    public async Task State_tells_the_approval_range_from_the_setting()
    {
        await ConfigureAsync();
        await GetRequiredService<ISettingManager>().SetGlobalAsync(AttendanceSettings.WeComApprovalMonthsAround, "2");

        var state = await Service.GetStateAsync(Code);

        // 打卡仍是周期被今天截断的那段，假勤是前后各两个月的整月
        (state.From, state.To).ShouldBe((new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 15)));
        (state.ApprovalFrom, state.ApprovalTo).ShouldBe((new DateOnly(2025, 11, 1), new DateOnly(2026, 3, 31)));
    }

    private static SyncRun RunningRun() => new(Guid.NewGuid(), null, SyncSource.WeComAttendance, SyncTrigger.Manual, SyncMode.Apply, null, Now.AddMinutes(-5));

    [Fact]
    public async Task Running_run_left_by_a_crash_does_not_block_start()
    {
        await ConfigureAsync();
        var abandoned = RunningRun();
        await InsertRunAsync(abandoned);
        var before = await Service.GetStateAsync(Code);
        before.Active.ShouldBeFalse();

        var state = await Service.StartAsync(Code);

        state.Active.ShouldBeTrue();
        var runs = await RunsAsync();
        runs.Single(r => r.Id == abandoned.Id).Status.ShouldBe(SyncRunStatus.Failed);
        runs.Single(r => r.Id == state.LastRun!.RunId).Status.ShouldBe(SyncRunStatus.Queued);
    }

    [Fact]
    public async Task Running_run_holding_the_lock_blocks_start()
    {
        await ConfigureAsync();
        await InsertRunAsync(RunningRun());

        await using (await GetRequiredService<IAbpDistributedLock>().TryAcquireAsync(WeComAttendanceSyncRunner.LockName(null)))
        {
            (await Service.GetStateAsync(Code)).Active.ShouldBeTrue();
            var ex = await Should.ThrowAsync<BusinessException>(() => Service.StartAsync(Code));
            ex.Code.ShouldBe(AttendanceErrorCodes.SyncAlreadyRunning);
        }

        (await RunsAsync()).ShouldHaveSingleItem().Status.ShouldBe(SyncRunStatus.Running);
    }

    [Fact]
    public async Task Job_fails_a_running_run_when_the_period_closed_before_the_retry()
    {
        await ConfigureAsync();
        var running = RunningRun();
        await InsertRunAsync(running);
        await ClosePeriodAsync();

        await Job.ExecuteAsync(new WeComPeriodSyncArgs(null, running.Id, Code));

        (await RunsAsync()).Single().Status.ShouldBe(SyncRunStatus.Failed);
        (await Service.GetStateAsync(Code)).Active.ShouldBeFalse();
    }

    [Fact]
    public async Task Unrecognized_approval_is_in_the_state_notices()
    {
        await ConfigureAsync();
        var odd = new WeComApproval("ODD-A", 5, AttendanceTestData.EmployeeAWeComId, Now, Now,
            new WeComVacation("事假", new WeComDateRange("hour", Now.AddDays(-9), Now.AddDays(-9).AddHours(2), 7200)), null, null);
        Client.ListApprovalNumbersAsync(Arg.Any<WeComConnection>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), 1, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new List<string> { "ODD-A" });
        Client.GetApprovalAsync(Arg.Any<WeComConnection>(), "ODD-A", Arg.Any<CancellationToken>()).Returns(new WeComApprovalLookup(odd, 0, null));
        var runId = await StartAsync();

        await Job.ExecuteAsync(new WeComPeriodSyncArgs(null, runId, Code));

        var run = (await Service.GetStateAsync(Code)).LastRun!;
        run.ToHandle.Single(g => g.Type == SyncRunItemType.UnrecognizedApproval).Items.ShouldContain(i => i.Message.Contains("ODD-A"));
    }

    [Fact]
    public async Task Enqueue_failure_does_not_block_the_next_start()
    {
        await ConfigureAsync();
        Jobs.EnqueueAsync(Arg.Any<WeComPeriodSyncArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>())
            .Returns(Task.FromException<string>(new InvalidOperationException("store down")), Task.FromResult("job"));

        await Should.ThrowAsync<InvalidOperationException>(() => Service.StartAsync(Code));

        (await RunsAsync()).ShouldHaveSingleItem().Status.ShouldBe(SyncRunStatus.Failed);
        (await Service.StartAsync(Code)).Active.ShouldBeTrue();
        (await RunsAsync()).Count(r => r.Status == SyncRunStatus.Queued).ShouldBe(1);
    }

    [Fact]
    public async Task Job_fails_run_when_period_closed_after_queueing()
    {
        await ConfigureAsync();
        var runId = await StartAsync();
        await ClosePeriodAsync();

        using (CultureHelper.Use("en"))
            await Job.ExecuteAsync(new WeComPeriodSyncArgs(null, runId, Code));

        var run = (await RunsAsync()).Single();
        run.Status.ShouldBe(SyncRunStatus.Failed);
        run.FailureReason!.ShouldContain("封账");
        await Client.DidNotReceiveWithAnyArgs().GetMembersAsync(default!, default);
    }

    [Fact]
    public async Task Job_runs_the_sync_and_state_reports_the_result()
    {
        await ConfigureAsync();
        var runId = await StartAsync();

        await Job.ExecuteAsync(new WeComPeriodSyncArgs(null, runId, Code));

        var state = await Service.GetStateAsync(Code);
        state.Active.ShouldBeFalse();
        state.LastRun!.RunId.ShouldBe(runId);
        state.LastRun.Status.ShouldNotBe(SyncRunStatus.Failed);
        state.LastRun.Members.ShouldBe(1);
        state.LastRun.CoveredEmployees.ShouldBe(1);
    }

    [Fact]
    public async Task Job_enqueues_inspection_when_finished()
    {
        await ConfigureAsync();
        var runId = await StartAsync();

        await Job.ExecuteAsync(new WeComPeriodSyncArgs(null, runId, Code));

        await Jobs.Received(1).EnqueueAsync(Arg.Is<InspectPeriodArgs>(a => a.PeriodCode == Code), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Job_swallows_failures()
    {
        await ConfigureAsync();
        Client.GetMembersAsync(Arg.Any<WeComConnection>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("boom"));
        var runId = await StartAsync();

        await Job.ExecuteAsync(new WeComPeriodSyncArgs(null, runId, Code));

        (await RunsAsync()).Single().Status.ShouldBe(SyncRunStatus.Failed);
        await Jobs.Received(1).EnqueueAsync(Arg.Is<InspectPeriodArgs>(a => a.PeriodCode == Code), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }
}

public class WeComPeriodSyncAppService_WithoutRunPermission_Tests : WeComPeriodSyncAppServiceTestBase
{
    protected override void AfterAddApplication(IServiceCollection services)
    {
        base.AfterAddApplication(services);
        var checker = Substitute.For<IPermissionChecker>();
        checker.IsGrantedAsync(Arg.Any<string>()).Returns(ci => ci.Arg<string>() != AttendancePermissions.Sync.Run);
        services.Replace(ServiceDescriptor.Singleton(checker));
        // 测试底座默认放行一切授权；这里换回真实的授权链，[Authorize] 才会真正检查权限
        services.Replace(ServiceDescriptor.Transient<IMethodInvocationAuthorizationService, MethodInvocationAuthorizationService>());
        services.Replace(ServiceDescriptor.Transient<IAbpAuthorizationService, AbpAuthorizationService>());
        services.Replace(ServiceDescriptor.Transient<IAuthorizationService, AbpAuthorizationService>());
    }

    [Fact]
    public async Task State_requires_permission()
    {
        await ConfigureAsync();

        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.GetStateAsync(Code));
        await Should.ThrowAsync<AbpAuthorizationException>(() => Service.StartAsync(Code));

        (await RunsAsync()).ShouldBeEmpty();
    }
}
