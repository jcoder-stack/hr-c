using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;

namespace JcStack.Attendance.Sync;

/// <summary>每隔几分钟为宿主与每个租户看一眼自动同步的时间点到了没有；到没到、排哪些周期由 <see cref="WeComAutoSyncScheduler"/> 判定。
/// 放在应用层：整期同步的前置条件与作业都在应用层。宿主要在初始化时用 AddBackgroundWorkerAsync 注册它，否则填了时间点也不会跑。</summary>
public class WeComAutoSyncWorker : AsyncPeriodicBackgroundWorkerBase, ITransientDependency
{
    public WeComAutoSyncWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory) : base(timer, serviceScopeFactory)
    {
        Timer.Period = (int)WeComAutoSyncSchedule.PollInterval.TotalMilliseconds;
        // 重启后不必等满一个间隔才补上已经到点的那次；同一个时间点成功过就不再排，启动即跑不会多排
        Timer.RunOnStart = true;
    }

    protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
    {
        var sp = workerContext.ServiceProvider;
        await RunTenantAsync(sp, null);

        IReadOnlyList<TenantConfiguration> tenants;
        try
        {
            tenants = await sp.GetRequiredService<ITenantStore>().GetListAsync();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to list tenants; only the host was checked for a due WeCom sync.");
            return;
        }
        foreach (var tenant in tenants)
            if (tenant.IsActive) await RunTenantAsync(sp, tenant.Id);
    }

    private async Task RunTenantAsync(IServiceProvider sp, Guid? tenantId)
    {
        using (sp.GetRequiredService<ICurrentTenant>().Change(tenantId))
        {
            try
            {
                // 多实例时只让一个去排：重复的排队记录靠「这个时间点已经排过且没失败」挡，但两个实例同时查会都查不到
                await using var handle = await sp.GetRequiredService<IAbpDistributedLock>().TryAcquireAsync($"Attendance:WeComAutoSync:{tenantId?.ToString() ?? "host"}");
                if (handle is null) return;
                await sp.GetRequiredService<WeComAutoSyncScheduler>().QueueDueAsync();
            }
            catch (Exception ex)
            {
                // 一个租户的设置或数据坏掉不该让排在后面的租户都同步不了
                Logger.LogWarning(ex, "Failed to check the due WeCom sync for tenant {TenantId}.", tenantId);
            }
        }
    }
}
