using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Schedule;

/// <summary>每天为宿主与每个租户各把排班地平线补足到「今天 + ScheduleHorizonMonths 个月」；按员工各自窗口判定缺口后按缺口起点分组，
/// 每组分别入队，一个人的配置问题不会拖着全员每天陪同重排整条地平线。</summary>
public class ScheduleHorizonWorker : AsyncPeriodicBackgroundWorkerBase, ITransientDependency
{
    public ScheduleHorizonWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory) : base(timer, serviceScopeFactory)
    {
        Timer.Period = 24 * 60 * 60 * 1000;
        // 应用重启后不等满 24 小时才补第一次；地平线本来就该在启动时立刻校验
        Timer.RunOnStart = true;
    }

    protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
    {
        var sp = workerContext.ServiceProvider;

        // 宿主那一轮与租户枚举同样可能因设置、锁或作业表故障而抛；不接住会让后面所有租户整天拿不到排班
        try
        {
            await RollTenantAsync(sp, null);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to roll the schedule horizon for the host tenant.");
        }

        IReadOnlyList<TenantConfiguration> tenants;
        try
        {
            tenants = await sp.GetRequiredService<ITenantStore>().GetListAsync();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to list tenants; only the host horizon was rolled.");
            return;
        }

        foreach (var tenant in tenants)
        {
            if (!tenant.IsActive)
            {
                Logger.LogDebug("Tenant {TenantId} is not active; horizon roll skipped.", tenant.Id);
                continue;
            }
            try
            {
                await RollTenantAsync(sp, tenant.Id);
            }
            catch (Exception ex)
            {
                // 一个租户的数据或配置坏掉不该让排在它后面的租户整天拿不到排班
                Logger.LogWarning(ex, "Failed to roll the schedule horizon for tenant {TenantId}.", tenant.Id);
            }
        }
    }

    private async Task RollTenantAsync(IServiceProvider sp, Guid? tenantId)
    {
        var settingProvider = sp.GetRequiredService<ISettingProvider>();
        var currentTenant = sp.GetRequiredService<ICurrentTenant>();

        using (currentTenant.Change(tenantId))
        using (Logger.BeginScope(new Dictionary<string, object?> { ["TenantId"] = tenantId }))
        {
            // 默认的 IAbpDistributedLock 实现只锁住本进程；真正跨实例要宿主接 Volo.Abp.DistributedLocking 的提供者（如 Redis）。
            // 拿不到锁说明另一实例正在滚同一个租户，这一轮直接让给它——24 小时的周期不差这一次
            var distributedLock = sp.GetRequiredService<IAbpDistributedLock>();
            await using var handle = await distributedLock.TryAcquireAsync($"Attendance:ScheduleHorizon:{(tenantId?.ToString() ?? "host")}");
            if (handle is null)
            {
                Logger.LogInformation("Another instance is rolling the schedule horizon; this round is skipped.");
                return;
            }

            var autoRoll = await settingProvider.GetAsync<bool>(AttendanceSettings.ScheduleHorizonAutoRoll);
            if (!autoRoll) return;

            var clock = sp.GetRequiredService<IClock>();
            var tenantTimeZone = sp.GetRequiredService<ITenantTimeZoneProvider>();
            var scheduleHorizon = sp.GetRequiredService<ScheduleHorizonManager>();
            var jobs = sp.GetRequiredService<IBackgroundJobManager>();
            var queue = sp.GetRequiredService<IScheduleRegenerationQueue>();
            var uowManager = sp.GetRequiredService<IUnitOfWorkManager>();

            var today = LocalTime.ToLocalDate(clock.Now, await tenantTimeZone.GetAsync());
            var horizonMonths = await settingProvider.GetAsync<int>(AttendanceSettings.ScheduleHorizonMonths);

            // 应用服务的方法会被自动包一层 UOW，但后台工作者没有这层拦截；不显式开 UOW 的话仓储取不到 DbContext，
            // 入队也只是把记录加进变更跟踪、从不落盘
            using var uow = uowManager.Begin(requiresNew: true, isTransactional: true);

            var check = await scheduleHorizon.FindHorizonGapsAsync(today, horizonMonths);
            if (check.ExpectedEmployeeCount == 0)
            {
                // 与「整段已覆盖」区分开：这是没人可评估，目录批量失活或考勤组被误停用时不该被读成地平线健康
                Logger.LogInformation("No employees expected at {HorizonEnd}; horizon check skipped.", today.AddMonths(horizonMonths));
                return;
            }
            if (check.Gaps.Count == 0)
            {
                Logger.LogInformation("Schedule horizon has no gap up to {HorizonEnd}.", today.AddMonths(horizonMonths));
                return;
            }

            var enqueued = new List<RegenerateScheduleArgs>();
            foreach (var gap in check.Gaps)
            {
                var args = new RegenerateScheduleArgs(tenantId, gap.EmployeeIds.ToList(), gap.From, gap.To);
                // 排队表是各实例共享的，所以这层去重即使没有真正的跨实例锁也能挡住重复重算
                if (await queue.HasPendingEquivalentAsync(args))
                {
                    Logger.LogInformation("Schedule regeneration for {Count} employee(s), {From}..{To} is already queued; skipped.", args.EmployeeIds!.Count, args.From, args.To);
                    continue;
                }
                await jobs.EnqueueAsync(args);
                enqueued.Add(args);
            }
            // 先提交事务，日志才落在真正入队成功之后；提交失败时不该留下与实际不符的「已入队」记录
            await uow.CompleteAsync();
            foreach (var args in enqueued)
            {
                Logger.LogInformation("Queued schedule regeneration for {Count} employee(s), {From}..{To}.", args.EmployeeIds!.Count, args.From, args.To);
            }
        }
    }
}
