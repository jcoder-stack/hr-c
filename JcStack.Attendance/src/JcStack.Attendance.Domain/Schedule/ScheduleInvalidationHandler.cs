using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Timing;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EventBus;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace JcStack.Attendance.Schedule;

/// <summary>把「配置变了，排班要跟着变」这件事统一落到一次入队。
/// 一次改动可能牵动几百人，同步重排会把请求拖死，所以异步入队；已有等价作业在排队时不再重复入队。</summary>
public class ScheduleInvalidationHandler : ILocalEventHandler<ScheduleInvalidatedEto>, ITransientDependency
{
    private readonly IBackgroundJobManager _jobs;
    private readonly ICurrentTenant _currentTenant;
    private readonly IClock _clock;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly ScheduleHorizonManager _scheduleHorizon;
    private readonly IScheduleRegenerationQueue _queue;

    public ScheduleInvalidationHandler(IBackgroundJobManager jobs, ICurrentTenant currentTenant, IClock clock,
        ITenantTimeZoneProvider tenantTimeZone, ScheduleHorizonManager scheduleHorizon, IScheduleRegenerationQueue queue)
    {
        _jobs = jobs;
        _currentTenant = currentTenant;
        _clock = clock;
        _tenantTimeZone = tenantTimeZone;
        _scheduleHorizon = scheduleHorizon;
        _queue = queue;
    }

    public virtual async Task HandleEventAsync(ScheduleInvalidatedEto eventData)
    {
        var today = LocalTime.ToLocalDate(_clock.Now, await _tenantTimeZone.GetAsync());
        var end = await _scheduleHorizon.GetRegenerationEndAsync(today);

        if (eventData.Dates is { Count: > 0 } dates)
        {
            // 晚于上界的日子还没生成排班，等地平线滚到那里自然按新配置生成
            foreach (var (segmentFrom, segmentTo) in Segments(dates.Where(d => d <= end)))
                await EnqueueAsync(new RegenerateScheduleArgs(_currentTenant.Id, null, segmentFrom, segmentTo));
            return;
        }

        var from = today;
        var to = end;
        if (eventData.CalendarYear is { } year)
        {
            // 区间取日历年度与重排上界的交集；不相交（年度在上界之外）时没有排班受影响
            from = Max(new DateOnly(year, 1, 1), today);
            to = Min(new DateOnly(year, 12, 31), end);
        }
        if (from > to) return;

        await EnqueueAsync(new RegenerateScheduleArgs(_currentTenant.Id, null, from, to));
    }

    private async Task EnqueueAsync(RegenerateScheduleArgs args)
    {
        if (await _queue.HasPendingEquivalentAsync(args)) return;
        await _jobs.EnqueueAsync(args);
    }

    /// <summary>把日期按连续段归并，每段一次重排。</summary>
    private static IEnumerable<(DateOnly From, DateOnly To)> Segments(IEnumerable<DateOnly> dates)
    {
        DateOnly? from = null, to = null;
        foreach (var date in dates.Distinct().Order())
        {
            if (to.HasValue && date == to.Value.AddDays(1))
            {
                to = date;
                continue;
            }
            if (from.HasValue) yield return (from.Value, to!.Value);
            from = to = date;
        }
        if (from.HasValue) yield return (from.Value, to!.Value);
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
