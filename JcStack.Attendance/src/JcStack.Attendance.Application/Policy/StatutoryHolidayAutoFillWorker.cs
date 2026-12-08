using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Volo.Abp.BackgroundWorkers;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;
using Volo.Abp.Threading;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Policy;

/// <summary>每年在窗口内拉取国家放假安排，并填进宿主与各租户那一年还是空的默认日历。
///
/// 拉取在宿主上下文做、全租户共用一份缓存（法定安排全国统一，按租户拉等于把请求量乘以租户数）；
/// 只在目标年还没拿到完整的已发布数据、且距上次尝试满间隔时才请求（完整见 <see cref="StatutoryHolidayYear.HasCompleteArrangement"/>，
/// 已发布但不完整的按未发布处理、继续按间隔请求）。拿到完整数据之后不再请求，但窗口内每天仍跑一遍填充：
/// 填充只填空日历、幂等，后来才打开开关或新建的租户也能补上。
/// 放在应用层：填充后的重算编排在应用层。</summary>
public class StatutoryHolidayAutoFillWorker : AsyncPeriodicBackgroundWorkerBase, ITransientDependency
{
    public const string FetchLockName = "Attendance:StatutoryHolidayAutoFetch";

    private readonly StatutoryHolidayAutoFetchOptions _options;

    public StatutoryHolidayAutoFillWorker(AbpAsyncTimer timer, IServiceScopeFactory serviceScopeFactory, IOptions<StatutoryHolidayAutoFetchOptions> options)
        : base(timer, serviceScopeFactory)
    {
        _options = options.Value;
        _options.Validate();
        Timer.Period = 24 * 60 * 60 * 1000;
        // 间隔按落库的最近尝试时刻判定，启动即跑不会让重启多出请求
        Timer.RunOnStart = true;
    }

    protected override async Task DoWorkAsync(PeriodicBackgroundWorkerContext workerContext)
    {
        var sp = workerContext.ServiceProvider;
        var cancellationToken = workerContext.CancellationToken;

        StatutoryHolidayYear? published;
        try
        {
            published = await FetchAsync(sp, cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to check the statutory holiday arrangement.");
            return;
        }
        if (published == null) return;

        try
        {
            await FillTenantAsync(sp, null, published, cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to auto-fill the {Year} default holiday calendar for the host tenant.", published.Year);
        }

        IReadOnlyList<TenantConfiguration> tenants;
        try
        {
            tenants = await sp.GetRequiredService<ITenantStore>().GetListAsync();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to list tenants; only the host calendar was auto-filled.");
            return;
        }

        foreach (var tenant in tenants)
        {
            if (cancellationToken.IsCancellationRequested) return;
            if (!tenant.IsActive) continue;
            try
            {
                await FillTenantAsync(sp, tenant.Id, published, cancellationToken);
            }
            catch (Exception ex)
            {
                // 一个租户的日历或设置坏掉不该让排在它后面的租户拿不到国家安排
                Logger.LogWarning(ex, "Failed to auto-fill the {Year} default holiday calendar for tenant {TenantId}.", published.Year, tenant.Id);
            }
        }
    }

    /// <summary>返回目标年完整的已发布安排；窗口外、未到间隔、未发布、不完整或取数失败时返回 null。</summary>
    private async Task<StatutoryHolidayYear?> FetchAsync(IServiceProvider sp, CancellationToken cancellationToken)
    {
        using (sp.GetRequiredService<ICurrentTenant>().Change(null))
        {
            var clock = sp.GetRequiredService<IClock>();
            var timeZone = await sp.GetRequiredService<ITenantTimeZoneProvider>().GetAsync();
            var today = LocalTime.ToLocalDate(clock.Now, timeZone);
            if (_options.TargetYearOf(today) is not { } year) return null;

            var region = (await sp.GetRequiredService<ISettingProvider>().GetOrNullAsync(AttendanceSettings.HolidayRegion))?.Trim();
            if (string.IsNullOrEmpty(region))
            {
                Logger.LogWarning("The host holiday region setting is empty; the {Year} statutory holiday arrangement is not fetched.", year);
                return null;
            }

            // 与 ScheduleHorizonWorker 同理：默认锁只锁本进程。拿不到锁说明另一实例正在拉取，填充也交给它
            await using var handle = await sp.GetRequiredService<IAbpDistributedLock>().TryAcquireAsync(FetchLockName, cancellationToken: cancellationToken);
            if (handle is null)
            {
                Logger.LogInformation("Another instance is fetching the statutory holiday arrangement; this round is skipped.");
                return null;
            }

            // 后台工作者没有应用服务那层自动 UOW，不显式开的话仓储取不到 DbContext，取数结果也不会落盘
            var uowManager = sp.GetRequiredService<IUnitOfWorkManager>();
            var fetcher = sp.GetRequiredService<StatutoryHolidayFetchManager>();

            StatutoryHolidayYear? cached;
            using (var uow = uowManager.Begin(requiresNew: true, isTransactional: false))
            {
                cached = await fetcher.FindCachedAsync(year, region, cancellationToken);
                await uow.CompleteAsync(cancellationToken);
            }
            if (cached != null && cached.HasCompleteArrangement()) return cached;
            // 按本地日期而不是时刻相减：每天醒来的时刻会漂几分钟，按时刻算会让「满 14 天」拖到第 15 天
            if (cached?.LastAttemptAtUtc is { } lastAttempt
                && today.DayNumber - LocalTime.ToLocalDate(lastAttempt, timeZone).DayNumber < _options.IntervalDays)
            {
                Logger.LogDebug("The {Year} statutory holiday arrangement was last attempted at {LastAttemptAtUtc}; waiting for the {IntervalDays}-day interval.",
                    year, lastAttempt, _options.IntervalDays);
                return null;
            }

            // 出网放在事务外：数据源慢或超时不该一直占着数据库连接和事务
            var response = await fetcher.QueryFeedAsync(year, region, cancellationToken);
            if (response == null)
            {
                Logger.LogWarning("No statutory holiday feed is registered for region {Region}; the {Year} arrangement is not fetched.", region, year);
                return null;
            }

            StatutoryHolidayYear record;
            using (var uow = uowManager.Begin(requiresNew: true, isTransactional: true))
            {
                record = await fetcher.RecordAsync(year, region, response, cancellationToken);
                await uow.CompleteAsync(cancellationToken);
            }

            if (record.LastError != null)
            {
                Logger.LogWarning("Fetching the {Year} statutory holiday arrangement failed: {Error}. Next attempt after {IntervalDays} day(s).",
                    year, record.LastError, _options.IntervalDays);
                return null;
            }
            if (!record.Published)
            {
                Logger.LogInformation("The {Year} statutory holiday arrangement is not published yet. Next attempt after {IntervalDays} day(s).",
                    year, _options.IntervalDays);
                return null;
            }
            if (!record.HasCompleteArrangement())
            {
                Logger.LogWarning("The {Year} statutory holiday arrangement for {Region} is incomplete ({DayOffCount} day-off and {WorkdayCount} make-up workday entries); it is not auto-filled. Next attempt after {IntervalDays} day(s).",
                    year, region,
                    record.Entries.Count(e => e.Type is HolidayEntryType.Public or HolidayEntryType.RestCompensation),
                    record.Entries.Count(e => e.Type == HolidayEntryType.WorkdayCompensation),
                    _options.IntervalDays);
                return null;
            }

            Logger.LogInformation("Fetched the published {Year} statutory holiday arrangement for {Region} ({Count} entries).", year, region, record.Entries.Count);
            return record;
        }
    }

    private async Task FillTenantAsync(IServiceProvider sp, Guid? tenantId, StatutoryHolidayYear published, CancellationToken cancellationToken)
    {
        using (sp.GetRequiredService<ICurrentTenant>().Change(tenantId))
        using (Logger.BeginScope(new Dictionary<string, object?> { ["TenantId"] = tenantId }))
        {
            await using var handle = await sp.GetRequiredService<IAbpDistributedLock>()
                .TryAcquireAsync($"Attendance:StatutoryHolidayAutoFill:{(tenantId?.ToString() ?? "host")}", cancellationToken: cancellationToken);
            if (handle is null)
            {
                Logger.LogInformation("Another instance is auto-filling the holiday calendar; this round is skipped.");
                return;
            }

            using var uow = sp.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true, isTransactional: true);
            var report = await sp.GetRequiredService<StatutoryCalendarAutoFiller>().FillAsync(published, cancellationToken);
            await uow.CompleteAsync(cancellationToken);

            // 填过之后日历不再是空的，之后每天都会落到「不写」；只有真正写入的那一次值得常规级别的日志
            if (report.Outcome is AutoFillOutcome.Created or AutoFillOutcome.Filled)
                Logger.LogInformation("Auto-filled the {Year} default holiday calendar from the statutory arrangement ({Outcome}).", published.Year, report.Outcome);
            else
                Logger.LogDebug("The {Year} default holiday calendar was not auto-filled ({Outcome}).", published.Year, report.Outcome);
        }
    }
}
