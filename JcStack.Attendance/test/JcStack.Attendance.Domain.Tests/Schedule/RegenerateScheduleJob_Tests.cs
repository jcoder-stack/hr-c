using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Timing;
using NSubstitute;
using Shouldly;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;
using Volo.Abp.Uow;
using Xunit;

namespace JcStack.Attendance.Schedule;

public class RegenerateScheduleJob_Tests
{
    private static readonly DateOnly From = new(2026, 6, 1);
    private static readonly DateOnly To = new(2026, 12, 9);

    /// <summary>作业在后台线程上跑，没有请求上下文；不显式切租户就会拿宿主租户的连接去重排租户的数据。
    /// 封账保护已下沉到 ScheduleManager 内部逐日跳过，作业把区间原样交下去。</summary>
    [Fact]
    public async Task ExecuteAsync_Switches_To_The_Args_Tenant_And_Passes_The_Explicit_Employees_Through()
    {
        var tenantId = Guid.NewGuid();
        var employeeIds = new List<Guid> { Guid.NewGuid(), Guid.NewGuid() };
        var currentTenant = Substitute.For<ICurrentTenant>();
        currentTenant.Change(Arg.Any<Guid?>()).Returns(Substitute.For<IDisposable>());
        var scheduleManager = BuildScheduleManagerSubstitute();
        scheduleManager.GenerateAsync(default, default, default).ReturnsForAnyArgs(new GenerateResult(1, 0, 0, 0, 0, []));
        var horizon = BuildHorizonManagerSubstitute();

        await BuildJob(scheduleManager, currentTenant, horizon).ExecuteAsync(new RegenerateScheduleArgs(tenantId, employeeIds, From, To));

        currentTenant.Received(1).Change(tenantId);
        await scheduleManager.Received(1).GenerateAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(employeeIds)), From, To);
        await horizon.DidNotReceiveWithAnyArgs().GetScheduledEmployeeIdsAsync(default, default, default);
    }

    /// <summary>EmployeeIds 为空表示区间内全员；作业必须先把候选人解析出来才能按批切分，
    /// 解析用的默认组来源要与 ScheduleManager 内部一致，否则两边对「谁归默认组管」的判断会漂移。</summary>
    [Fact]
    public async Task ExecuteAsync_Resolves_The_Full_Employee_Set_Through_The_Horizon_Manager_When_EmployeeIds_Is_Null()
    {
        var tenantId = Guid.NewGuid();
        var defaultGroupId = Guid.NewGuid();
        var resolvedIds = new List<Guid> { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var currentTenant = Substitute.For<ICurrentTenant>();
        currentTenant.Change(Arg.Any<Guid?>()).Returns(Substitute.For<IDisposable>());
        var scheduleManager = BuildScheduleManagerSubstitute();
        scheduleManager.GenerateAsync(default, default, default).ReturnsForAnyArgs(new GenerateResult(1, 0, 0, 0, 0, []));
        var horizon = BuildHorizonManagerSubstitute();
        horizon.GetDefaultGroupIdAsync().Returns(defaultGroupId);
        horizon.GetScheduledEmployeeIdsAsync(From, To, defaultGroupId).Returns(resolvedIds);

        await BuildJob(scheduleManager, currentTenant, horizon).ExecuteAsync(new RegenerateScheduleArgs(tenantId, null, From, To));

        await scheduleManager.Received(1).GenerateAsync(
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.SequenceEqual(resolvedIds)), From, To);
    }

    /// <summary>整段重排最多 520 人 × 400 天摊在一个事务性 UOW 里，实体常驻同一变更跟踪器；
    /// 按员工分批、每批独立事务，才能把内存占用与单个事务的行数钉在固定上限内。</summary>
    [Fact]
    public async Task ExecuteAsync_Splits_A_Large_Employee_Set_Into_Fixed_Size_Batches_Each_In_Its_Own_Transaction()
    {
        var employeeIds = Enumerable.Range(0, 120).Select(_ => Guid.NewGuid()).ToList();
        var currentTenant = Substitute.For<ICurrentTenant>();
        currentTenant.Change(Arg.Any<Guid?>()).Returns(Substitute.For<IDisposable>());
        var scheduleManager = BuildScheduleManagerSubstitute();
        var seenBatches = new List<IReadOnlyCollection<Guid>>();
        scheduleManager.GenerateAsync(Arg.Any<IReadOnlyCollection<Guid>>(), From, To)
            .Returns(ci =>
            {
                var batch = (IReadOnlyCollection<Guid>)ci[0]!;
                seenBatches.Add(batch);
                return new GenerateResult(batch.Count, batch.Count, 0, 0, 0, []);
            });
        var horizon = BuildHorizonManagerSubstitute();
        var uowManager = Substitute.For<IUnitOfWorkManager>();
        uowManager.Begin(Arg.Any<AbpUnitOfWorkOptions>(), Arg.Any<bool>()).Returns(_ => Substitute.For<IUnitOfWork>());

        await new RegenerateScheduleJob(uowManager, currentTenant, scheduleManager, horizon)
            .ExecuteAsync(new RegenerateScheduleArgs(Guid.NewGuid(), employeeIds, From, To));

        seenBatches.Select(b => b.Count).ShouldBe(new[] { 50, 50, 20 });
        seenBatches.SelectMany(b => b).Distinct().Count().ShouldBe(120);
        seenBatches.SelectMany(b => b).ToHashSet().SetEquals(employeeIds).ShouldBeTrue();
        uowManager.Received(3).Begin(Arg.Any<AbpUnitOfWorkOptions>(), Arg.Any<bool>());
    }

    private static ScheduleManager BuildScheduleManagerSubstitute()
        => Substitute.For<ScheduleManager>(
            Substitute.For<IEmployeeAssignmentRepository>(),
            Substitute.For<IScheduleOverrideRepository>(),
            Substitute.For<IAttendanceGroupRepository>(),
            Substitute.For<IShiftRepository>(),
            Substitute.For<IHolidayCalendarRepository>(),
            Substitute.For<IEmployeeDayScheduleRepository>(),
            Substitute.For<IEmployeeRepository>(),
            Substitute.For<ISettingProvider>(),
            Substitute.For<ITenantTimeZoneProvider>(),
            Substitute.For<IClosedPeriodGuard>(),
            BuildHorizonManagerSubstitute(),
            (ShiftMatchEvidenceLoader)null!,
            Substitute.For<IScheduleGenerationLock>());

    private static ScheduleHorizonManager BuildHorizonManagerSubstitute()
        => Substitute.For<ScheduleHorizonManager>(
            Substitute.For<IEmployeeAssignmentRepository>(), Substitute.For<IAttendanceGroupRepository>(),
            Substitute.For<IEmployeeDayScheduleRepository>(), Substitute.For<IEmployeeRepository>(), Substitute.For<ISettingProvider>());

    private static RegenerateScheduleJob BuildJob(ScheduleManager scheduleManager, ICurrentTenant currentTenant, ScheduleHorizonManager horizon)
    {
        var uowManager = Substitute.For<IUnitOfWorkManager>();
        uowManager.Begin(Arg.Any<AbpUnitOfWorkOptions>(), Arg.Any<bool>()).Returns(Substitute.For<IUnitOfWork>());

        return new RegenerateScheduleJob(uowManager, currentTenant, scheduleManager, horizon);
    }
}
