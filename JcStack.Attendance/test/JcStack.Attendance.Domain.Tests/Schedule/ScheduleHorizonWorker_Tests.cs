using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class ScheduleHorizonWorker_Tests
{
    private static readonly DateOnly Today = new(2026, 9, 9);
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();

    private static EmployeeScheduleCoverage Contiguous(Guid id, DateOnly first, DateOnly last)
        => new(id, first, last, last.DayNumber - first.DayNumber + 1);

    [Fact]
    public async Task Worker_Does_Not_Enqueue_When_AutoRoll_Setting_Is_False()
    {
        var settingProvider = Substitute.For<ISettingProvider>();
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonAutoRoll).Returns("false");
        var jobs = Substitute.For<IBackgroundJobManager>();
        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        var sp = BuildServiceProvider(settingProvider, jobs, Substitute.For<ICurrentTenant>(), Substitute.For<IClock>(), Substitute.For<ITenantTimeZoneProvider>(), schedules);

        await new TestWorker().InvokeAsync(sp);

        await jobs.DidNotReceive().EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await schedules.DidNotReceive().GetCoverageAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<System.Threading.CancellationToken>());
    }

    [Fact]
    public async Task Worker_Enqueues_Gap_Only_When_AutoRoll_Enabled_And_Gap_Exists()
    {
        var settingProvider = Substitute.For<ISettingProvider>();
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonAutoRoll).Returns("true");
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonMonths).Returns("3");

        var currentTenant = Substitute.For<ICurrentTenant>();
        currentTenant.Change(Arg.Any<Guid?>()).Returns(Substitute.For<IDisposable>());

        var clock = Substitute.For<IClock>();
        clock.Now.Returns(Today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

        var tenantTimeZone = Substitute.For<ITenantTimeZoneProvider>();
        tenantTimeZone.GetAsync().Returns(TimeZoneInfo.Utc);

        var maxExisting = Today.AddMonths(1);
        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        schedules.GetCoverageAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(ci => ci.Arg<IReadOnlyCollection<Guid>>().Select(id => Contiguous(id, Today, maxExisting)).ToList());

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProvider(settingProvider, jobs, currentTenant, clock, tenantTimeZone, schedules);

        await new TestWorker().InvokeAsync(sp);

        // 缺口只是「已有排班之后 → 地平线」，不是整段 [今天, 地平线]；单人单组时也要带上这组的员工，不是全员扫描
        await jobs.Received(1).EnqueueAsync(
            Arg.Is<RegenerateScheduleArgs>(a => a.EmployeeIds != null && a.EmployeeIds.Count == 1 && a.From == maxExisting.AddDays(1) && a.To == Today.AddMonths(3)),
            Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Worker_Does_Not_Enqueue_When_No_Employees_Are_Expected()
    {
        // 没人参与判定（目录批量失活等）和「有人参与但无缺口」是两种不同的健康信号，工作者都不入队，
        // 但要各自钉住走的是哪一支——ExpectedEmployeeCount 为 0 这一支若被删掉，会落到下面判定 Gaps 的分支
        var settingProvider = Substitute.For<ISettingProvider>();
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonAutoRoll).Returns("true");
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonMonths).Returns("3");

        var manager = BuildManagerDouble();
        manager.FindHorizonGapsAsync(Arg.Any<DateOnly>(), Arg.Any<int>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(new ScheduleHorizonCheck(0, new[] { new ScheduleHorizonGap(Today, Today.AddMonths(3), new[] { A }) }));

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProviderWithManager(manager, settingProvider, jobs);

        await new TestWorker().InvokeAsync(sp);

        await jobs.DidNotReceive().EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Worker_Does_Not_Enqueue_When_Employees_Expected_But_No_Gap()
    {
        var settingProvider = Substitute.For<ISettingProvider>();
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonAutoRoll).Returns("true");
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonMonths).Returns("3");

        var manager = BuildManagerDouble();
        manager.FindHorizonGapsAsync(Arg.Any<DateOnly>(), Arg.Any<int>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(new ScheduleHorizonCheck(3, Array.Empty<ScheduleHorizonGap>()));

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProviderWithManager(manager, settingProvider, jobs);

        await new TestWorker().InvokeAsync(sp);

        await jobs.DidNotReceive().EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Worker_Enqueues_One_Job_Per_Gap_Group()
    {
        // 一个人的洞从更早开始，其余人只缺尾部那一天——两组要分别入队，不能合成一个大区间
        var jobs = await RunWorkerWithGapsAsync(
            new ScheduleHorizonGap(Today, Today.AddMonths(3), new[] { A }),
            new ScheduleHorizonGap(Today.AddMonths(3), Today.AddMonths(3), new[] { B }));

        await jobs.Received(1).EnqueueAsync(Arg.Is<RegenerateScheduleArgs>(a =>
            a.EmployeeIds != null && a.EmployeeIds.Count == 1 && a.EmployeeIds[0] == A && a.From == Today));
        await jobs.Received(1).EnqueueAsync(Arg.Is<RegenerateScheduleArgs>(a =>
            a.EmployeeIds != null && a.EmployeeIds.Count == 1 && a.EmployeeIds[0] == B && a.From == Today.AddMonths(3)));
        // 排他断言只钉住了各组自己的成员，不代表没有夹带；总入队数把「多入队一条全员级作业」也纳入监视范围
        await jobs.Received(2).EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Worker_Rolls_The_Host_And_Every_Tenant()
    {
        // 租户各有各的排班配置与日历；只滚宿主的话，租户的地平线会静默停在建户那天
        var t1 = Guid.NewGuid();
        var t2 = Guid.NewGuid();
        var tenants = Substitute.For<ITenantStore>();
        tenants.GetListAsync(Arg.Any<bool>()).Returns(new List<TenantConfiguration> { new(t1, "t1"), new(t2, "t2") });

        var currentTenant = Substitute.For<ICurrentTenant>();
        currentTenant.Change(Arg.Any<Guid?>()).Returns(Substitute.For<IDisposable>());

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProvider(RollingSettings(), jobs, currentTenant, UtcClockAtToday(), UtcTimeZone(), CoverageUpTo(Today.AddMonths(1)), tenants);

        await new TestWorker().InvokeAsync(sp);

        currentTenant.Received(1).Change(null);
        currentTenant.Received(1).Change(t1);
        currentTenant.Received(1).Change(t2);
        await jobs.Received(1).EnqueueAsync(Arg.Is<RegenerateScheduleArgs>(a => a.TenantId == null), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await jobs.Received(1).EnqueueAsync(Arg.Is<RegenerateScheduleArgs>(a => a.TenantId == t1), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await jobs.Received(1).EnqueueAsync(Arg.Is<RegenerateScheduleArgs>(a => a.TenantId == t2), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await jobs.Received(3).EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Worker_Keeps_Rolling_Other_Tenants_When_One_Throws()
    {
        // 一个租户的数据坏掉不该让排在它后面的租户整天拿不到排班
        var t1 = Guid.NewGuid();
        var t2 = Guid.NewGuid();
        var tenants = Substitute.For<ITenantStore>();
        tenants.GetListAsync(Arg.Any<bool>()).Returns(new List<TenantConfiguration> { new(t1, "t1"), new(t2, "t2") });

        Guid? inTenant = null;
        var currentTenant = Substitute.For<ICurrentTenant>();
        currentTenant.Change(Arg.Any<Guid?>()).Returns(ci =>
        {
            inTenant = ci.Arg<Guid?>();
            return Substitute.For<IDisposable>();
        });

        var maxExisting = Today.AddMonths(1);
        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        schedules.GetCoverageAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(ci => inTenant == t1
                ? throw new InvalidOperationException("t1 broken")
                : ci.Arg<IReadOnlyCollection<Guid>>().Select(id => Contiguous(id, Today, maxExisting)).ToList());

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProvider(RollingSettings(), jobs, currentTenant, UtcClockAtToday(), UtcTimeZone(), schedules, tenants);

        await new TestWorker().InvokeAsync(sp);

        await jobs.Received(1).EnqueueAsync(Arg.Is<RegenerateScheduleArgs>(a => a.TenantId == t2), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await jobs.Received(2).EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Worker_Skips_A_Gap_Whose_Equivalent_Job_Is_Already_Queued()
    {
        // 另一实例（或上一轮）已经排了同租户、同人、同区间的作业；再排一条只会让同一段排班被重算两遍
        var queue = Substitute.For<IScheduleRegenerationQueue>();
        queue.HasPendingEquivalentAsync(Arg.Is<RegenerateScheduleArgs>(a => a.EmployeeIds != null && a.EmployeeIds.Contains(A))).Returns(true);

        var manager = BuildManagerDouble();
        manager.FindHorizonGapsAsync(Arg.Any<DateOnly>(), Arg.Any<int>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(new ScheduleHorizonCheck(2, new[]
            {
                new ScheduleHorizonGap(Today, Today.AddMonths(3), new[] { A }),
                new ScheduleHorizonGap(Today.AddMonths(3), Today.AddMonths(3), new[] { B })
            }));

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProviderWithManager(manager, RollingSettings(), jobs, queue);

        await new TestWorker().InvokeAsync(sp);

        await jobs.Received(1).EnqueueAsync(Arg.Is<RegenerateScheduleArgs>(a => a.EmployeeIds != null && a.EmployeeIds[0] == B),
            Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await jobs.Received(1).EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Worker_Skips_A_Tenant_Whose_Roll_Is_Already_Running()
    {
        // 拿不到锁说明别的实例正在滚这个租户；等下一轮，不要两个实例同时算同一批缺口
        var distributedLock = Substitute.For<IAbpDistributedLock>();
        distributedLock.TryAcquireAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns((IAbpDistributedLockHandle?)null);

        var manager = BuildManagerDouble();
        manager.FindHorizonGapsAsync(Arg.Any<DateOnly>(), Arg.Any<int>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(new ScheduleHorizonCheck(1, new[] { new ScheduleHorizonGap(Today, Today.AddMonths(3), new[] { A }) }));

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProviderWithManager(manager, RollingSettings(), jobs, distributedLock: distributedLock);

        await new TestWorker().InvokeAsync(sp);

        await jobs.DidNotReceive().EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await manager.DidNotReceive().FindHorizonGapsAsync(Arg.Any<DateOnly>(), Arg.Any<int>(), Arg.Any<System.Threading.CancellationToken>());
    }

    [Fact]
    public async Task Worker_Skips_Inactive_Tenants()
    {
        // 停用的租户不该继续生成排班，也不该为它占着锁与队列
        var active = Guid.NewGuid();
        var inactive = Guid.NewGuid();
        var tenants = Substitute.For<ITenantStore>();
        tenants.GetListAsync(Arg.Any<bool>()).Returns(new List<TenantConfiguration>
        {
            new(active, "active"),
            new(inactive, "inactive") { IsActive = false }
        });

        var currentTenant = Substitute.For<ICurrentTenant>();
        currentTenant.Change(Arg.Any<Guid?>()).Returns(Substitute.For<IDisposable>());

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProvider(RollingSettings(), jobs, currentTenant, UtcClockAtToday(), UtcTimeZone(), CoverageUpTo(Today.AddMonths(1)), tenants);

        await new TestWorker().InvokeAsync(sp);

        currentTenant.DidNotReceive().Change(inactive);
        await jobs.Received(1).EnqueueAsync(Arg.Is<RegenerateScheduleArgs>(a => a.TenantId == active), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await jobs.Received(2).EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Worker_Keeps_Rolling_Tenants_When_The_Host_Roll_Throws()
    {
        // 宿主那一轮抛出时若不接住，所有租户会跟着一起整天拿不到排班
        var t1 = Guid.NewGuid();
        var tenants = Substitute.For<ITenantStore>();
        tenants.GetListAsync(Arg.Any<bool>()).Returns(new List<TenantConfiguration> { new(t1, "t1") });

        Guid? inTenant = null;
        var currentTenant = Substitute.For<ICurrentTenant>();
        currentTenant.Change(Arg.Any<Guid?>()).Returns(ci =>
        {
            inTenant = ci.Arg<Guid?>();
            return Substitute.For<IDisposable>();
        });

        var maxExisting = Today.AddMonths(1);
        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        schedules.GetCoverageAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(ci => inTenant == null
                ? throw new InvalidOperationException("host broken")
                : ci.Arg<IReadOnlyCollection<Guid>>().Select(id => Contiguous(id, Today, maxExisting)).ToList());

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProvider(RollingSettings(), jobs, currentTenant, UtcClockAtToday(), UtcTimeZone(), schedules, tenants);

        await new TestWorker().InvokeAsync(sp);

        await jobs.Received(1).EnqueueAsync(Arg.Is<RegenerateScheduleArgs>(a => a.TenantId == t1), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await jobs.Received(1).EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task Worker_Stops_After_The_Host_When_Tenant_Listing_Throws()
    {
        // 租户列表读不到时无从知道该滚谁；宿主这一轮的成果要留下，但不能凭空猜租户
        var tenants = Substitute.For<ITenantStore>();
        tenants.GetListAsync(Arg.Any<bool>()).ThrowsAsync(new InvalidOperationException("tenant store down"));

        var currentTenant = Substitute.For<ICurrentTenant>();
        currentTenant.Change(Arg.Any<Guid?>()).Returns(Substitute.For<IDisposable>());

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProvider(RollingSettings(), jobs, currentTenant, UtcClockAtToday(), UtcTimeZone(), CoverageUpTo(Today.AddMonths(1)), tenants);

        await new TestWorker().InvokeAsync(sp);

        await jobs.Received(1).EnqueueAsync(Arg.Is<RegenerateScheduleArgs>(a => a.TenantId == null), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await jobs.Received(1).EnqueueAsync(Arg.Any<RegenerateScheduleArgs>(), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        currentTenant.Received(1).Change(null);
        currentTenant.DidNotReceive().Change(Arg.Is<Guid?>(id => id.HasValue));
    }

    private static ISettingProvider RollingSettings()
    {
        var settingProvider = Substitute.For<ISettingProvider>();
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonAutoRoll).Returns("true");
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonMonths).Returns("3");
        return settingProvider;
    }

    private static IClock UtcClockAtToday()
    {
        var clock = Substitute.For<IClock>();
        clock.Now.Returns(Today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        return clock;
    }

    private static ITenantTimeZoneProvider UtcTimeZone()
    {
        var tenantTimeZone = Substitute.For<ITenantTimeZoneProvider>();
        tenantTimeZone.GetAsync().Returns(TimeZoneInfo.Utc);
        return tenantTimeZone;
    }

    private static IEmployeeDayScheduleRepository CoverageUpTo(DateOnly maxExisting)
    {
        var schedules = Substitute.For<IEmployeeDayScheduleRepository>();
        schedules.GetCoverageAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(ci => ci.Arg<IReadOnlyCollection<Guid>>().Select(id => Contiguous(id, Today, maxExisting)).ToList());
        return schedules;
    }

    private static async Task<IBackgroundJobManager> RunWorkerWithGapsAsync(params ScheduleHorizonGap[] gaps)
    {
        var settingProvider = Substitute.For<ISettingProvider>();
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonAutoRoll).Returns("true");
        settingProvider.GetOrNullAsync(AttendanceSettings.ScheduleHorizonMonths).Returns("3");

        var manager = BuildManagerDouble();
        manager.FindHorizonGapsAsync(Arg.Any<DateOnly>(), Arg.Any<int>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(new ScheduleHorizonCheck(gaps.SelectMany(g => g.EmployeeIds).Distinct().Count(), gaps));

        var jobs = Substitute.For<IBackgroundJobManager>();
        var sp = BuildServiceProviderWithManager(manager, settingProvider, jobs);

        await new TestWorker().InvokeAsync(sp);

        return jobs;
    }

    private static ScheduleHorizonManager BuildManagerDouble()
        => Substitute.For<ScheduleHorizonManager>(
            Substitute.For<IEmployeeAssignmentRepository>(), Substitute.For<IAttendanceGroupRepository>(),
            Substitute.For<IEmployeeDayScheduleRepository>(), Substitute.For<IEmployeeRepository>(), Substitute.For<ISettingProvider>());

    private static IServiceProvider BuildServiceProviderWithManager(ScheduleHorizonManager manager, ISettingProvider settingProvider, IBackgroundJobManager jobs,
        IScheduleRegenerationQueue? queue = null, IAbpDistributedLock? distributedLock = null)
    {
        var uowManager = Substitute.For<IUnitOfWorkManager>();
        uowManager.Begin(Arg.Any<AbpUnitOfWorkOptions>(), Arg.Any<bool>()).Returns(Substitute.For<IUnitOfWork>());

        var currentTenant = Substitute.For<ICurrentTenant>();
        currentTenant.Change(Arg.Any<Guid?>()).Returns(Substitute.For<IDisposable>());

        var clock = Substitute.For<IClock>();
        clock.Now.Returns(Today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

        var tenantTimeZone = Substitute.For<ITenantTimeZoneProvider>();
        tenantTimeZone.GetAsync().Returns(TimeZoneInfo.Utc);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(settingProvider);
        services.AddSingleton(jobs);
        services.AddSingleton<ICurrentTenant>(currentTenant);
        services.AddSingleton<IClock>(clock);
        services.AddSingleton<ITenantTimeZoneProvider>(tenantTimeZone);
        services.AddSingleton(uowManager);
        services.AddSingleton(manager);
        services.AddSingleton(EmptyTenantStore());
        services.AddSingleton(queue ?? NothingQueued());
        services.AddSingleton(distributedLock ?? AlwaysAcquired());
        return services.BuildServiceProvider();
    }

    private static IServiceProvider BuildServiceProvider(ISettingProvider settingProvider, IBackgroundJobManager jobs, ICurrentTenant currentTenant,
        IClock clock, ITenantTimeZoneProvider tenantTimeZone, IEmployeeDayScheduleRepository schedules, ITenantStore? tenantStore = null,
        IScheduleRegenerationQueue? queue = null, IAbpDistributedLock? distributedLock = null)
    {
        var uowManager = Substitute.For<IUnitOfWorkManager>();
        uowManager.Begin(Arg.Any<AbpUnitOfWorkOptions>(), Arg.Any<bool>()).Returns(Substitute.For<IUnitOfWork>());

        var employeeId = Guid.NewGuid();
        var group = NewActiveGroup();
        var assignments = Substitute.For<IEmployeeAssignmentRepository>();
        assignments.GetEmployeeIdsActiveInRangeAsync(Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<IReadOnlyCollection<Guid>?>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(new List<Guid> { employeeId });
        assignments.GetListByEmployeesInRangeAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(new List<EmployeeAssignment> { new(Guid.NewGuid(), null, employeeId, group.Id, new DateOnly(2026, 1, 1), null, AssignmentSource.Manual, null) });
        var groups = Substitute.For<IAttendanceGroupRepository>();
        groups.GetListAsync(Arg.Any<bool>(), Arg.Any<System.Threading.CancellationToken>()).Returns(new List<AttendanceGroup> { group });
        var employees = Substitute.For<IEmployeeRepository>();
        employees.GetListByIdsAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<bool>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(new List<Employee> { new(employeeId, null, "E") });

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(settingProvider);
        services.AddSingleton(jobs);
        services.AddSingleton(currentTenant);
        services.AddSingleton(clock);
        services.AddSingleton(tenantTimeZone);
        services.AddSingleton(schedules);
        services.AddSingleton(uowManager);
        services.AddSingleton(new ScheduleHorizonManager(assignments, groups, schedules, employees, settingProvider));
        services.AddSingleton(tenantStore ?? EmptyTenantStore());
        services.AddSingleton(queue ?? NothingQueued());
        services.AddSingleton(distributedLock ?? AlwaysAcquired());
        return services.BuildServiceProvider();
    }

    private static IScheduleRegenerationQueue NothingQueued()
        => Substitute.For<IScheduleRegenerationQueue>();

    private static IAbpDistributedLock AlwaysAcquired()
    {
        var distributedLock = Substitute.For<IAbpDistributedLock>();
        distributedLock.TryAcquireAsync(Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(Substitute.For<IAbpDistributedLockHandle>());
        return distributedLock;
    }

    private static ITenantStore EmptyTenantStore()
    {
        var tenantStore = Substitute.For<ITenantStore>();
        tenantStore.GetListAsync(Arg.Any<bool>()).Returns(new List<TenantConfiguration>());
        return tenantStore;
    }

    private static AttendanceGroup NewActiveGroup()
        => new(Guid.NewGuid(), null, "AG", "活跃组", WorkPattern.Weekly(Guid.NewGuid(), new[] { DayOfWeek.Sunday }), new[]
        {
            new OvertimeRule(DayKindCategory.Workday, OvertimeCompensation.Pay, 1.5m, 30, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.RestDay, OvertimeCompensation.Pay, 2m, 30, RoundingMode.Down, null),
            new OvertimeRule(DayKindCategory.PublicHoliday, OvertimeCompensation.Pay, 3m, 30, RoundingMode.Down, null)
        });

    private sealed class TestWorker : ScheduleHorizonWorker
    {
        public TestWorker() : base(new AbpAsyncTimer(), Substitute.For<IServiceScopeFactory>()) { }

        public Task InvokeAsync(IServiceProvider sp)
        {
            LazyServiceProvider = new AbpLazyServiceProvider(sp);
            return DoWorkAsync(new PeriodicBackgroundWorkerContext(sp));
        }
    }
}
