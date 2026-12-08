using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Volo.Abp;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Schedule;

/// <summary>每天对账生效日或失效次日刚到来的分配规则。规则只是日期走到了，没有任何写操作会触发对账：
/// 到期规则让出的人不会被对手规则收回，新生效规则的成员也不会长出分配。回看窗口保证边界日落在漏跑期间的规则仍会被对账，
/// 新建的分配也回填到窗口起点（跳过已有分配、别的规则管辖或冲突的日子与已封账周期），漏跑的那几天不留断档；对账幂等，重叠重跑无副作用。</summary>
public class AssignmentRuleDateWorker : AsyncPeriodicBackgroundWorkerBase, ITransientDependency
{
    private readonly AttendanceOptions _options;

    public AssignmentRuleDateWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory, IOptions<AttendanceOptions> options)
        : base(timer, serviceScopeFactory)
    {
        _options = options.Value;
        // 回看 0 天会让窗口为空、worker 静默空转；周期超出 int 毫秒会溢出，过短则等于持续对账
        Check.Range(_options.AssignmentRuleDateLookBackDays, nameof(AttendanceOptions.AssignmentRuleDateLookBackDays), 1, int.MaxValue);
        if (_options.AssignmentRuleDateWorkerPeriod < TimeSpan.FromMinutes(1) || _options.AssignmentRuleDateWorkerPeriod > TimeSpan.FromDays(7))
            throw new ArgumentOutOfRangeException(nameof(AttendanceOptions.AssignmentRuleDateWorkerPeriod), _options.AssignmentRuleDateWorkerPeriod,
                "AssignmentRuleDateWorkerPeriod must be between 1 minute and 7 days.");
        Timer.Period = (int)_options.AssignmentRuleDateWorkerPeriod.TotalMilliseconds;
        // 宿主重启时可能恰好错过了当天那一轮，启动即补
        Timer.RunOnStart = true;
    }

    protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
    {
        var sp = workerContext.ServiceProvider;

        try
        {
            await ReconcileTenantAsync(sp, null);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to reconcile dated assignment rules for the host tenant.");
        }

        IReadOnlyList<TenantConfiguration> tenants;
        try
        {
            tenants = await sp.GetRequiredService<ITenantStore>().GetListAsync();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to list tenants; only the host rules were reconciled.");
            return;
        }

        foreach (var tenant in tenants.Where(t => t.IsActive))
        {
            try
            {
                await ReconcileTenantAsync(sp, tenant.Id);
            }
            catch (Exception ex)
            {
                // 一个租户的数据坏掉不该让排在它后面的租户错过当天的规则切换
                Logger.LogWarning(ex, "Failed to reconcile dated assignment rules for tenant {TenantId}.", tenant.Id);
            }
        }
    }

    /// <summary>对账单个租户里边界日落在 (今天 − 回看天数, 今天] 的规则，有改动就请求重排。</summary>
    public virtual async Task<ExpansionOutcome> ReconcileTenantAsync(IServiceProvider sp, Guid? tenantId)
    {
        var currentTenant = sp.GetRequiredService<ICurrentTenant>();
        using (currentTenant.Change(tenantId))
        using (Logger.BeginScope(new Dictionary<string, object?> { ["TenantId"] = tenantId }))
        {
            // 与 ScheduleHorizonWorker 同理：拿不到锁说明另一实例正在对账同一租户，这一轮让给它
            var distributedLock = sp.GetRequiredService<IAbpDistributedLock>();
            await using var handle = await distributedLock.TryAcquireAsync($"Attendance:AssignmentRuleDates:{(tenantId?.ToString() ?? "host")}");
            if (handle is null)
            {
                Logger.LogInformation("Another instance is reconciling dated assignment rules; this round is skipped.");
                return ExpansionOutcome.Empty;
            }

            var clock = sp.GetRequiredService<IClock>();
            var tenantTimeZone = sp.GetRequiredService<ITenantTimeZoneProvider>();
            var rules = sp.GetRequiredService<IAssignmentRuleRepository>();
            var expander = sp.GetRequiredService<AssignmentRuleExpander>();
            var regeneration = sp.GetRequiredService<ScheduleRegenerationRequester>();
            var rescheduler = sp.GetRequiredService<EmploymentChangeRescheduler>();

            // 后台工作者没有应用服务那层自动 UOW，不显式开的话仓储取不到 DbContext，入队也不会落盘
            using var uow = sp.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);

            var today = LocalTime.ToLocalDate(clock.Now, await tenantTimeZone.GetAsync());
            var from = today.AddDays(1 - _options.AssignmentRuleDateLookBackDays);
            var dated = await rules.GetListWithBoundaryInAsync(from, today);
            if (dated.Count == 0) return ExpansionOutcome.Empty;

            var outcome = await expander.ExpandForRulesAsync(dated, today, backfillFrom: from);
            if (outcome.EarliestEffectiveDate is { } earliest && earliest < today)
                await rescheduler.RequestFromAsync(outcome.AffectedEmployeeIds, earliest);
            else
                await regeneration.RequestAsync(outcome.AffectedEmployeeIds, today, null);
            await uow.CompleteAsync();

            Logger.LogInformation("Reconciled {RuleCount} dated assignment rule(s) from {From} to {Today}: {Created} created, {Updated} updated, {Closed} closed.",
                dated.Count, from, today, outcome.Created, outcome.Updated, outcome.Closed);
            return outcome;
        }
    }
}
