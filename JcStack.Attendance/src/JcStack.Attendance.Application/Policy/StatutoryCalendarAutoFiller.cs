using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Policy;

/// <param name="RecalculationSkipped">有核算结果但没能入队重算的周期（封账中、已有重叠的重算等）。</param>
public sealed record StatutoryCalendarAutoFillReport(AutoFillOutcome Outcome, IReadOnlyList<SkippedPeriodDto> RecalculationSkipped);

/// <summary>自动填充一个租户的默认日历，再把受影响的已核算日子入队重算。
///
/// 放在应用层而不是领域层：重算影响面由 <see cref="ConfigChangeRecalculationPlanner"/> 计算，它属于应用层。
/// 不做成应用服务：后台作业没有登录用户，不能经过带授权的应用服务，也不该暴露成接口。
/// 11–12 月填下一年时那一年还没有核算结果，影响面为空；1 月补填当年时才可能真的重算。
/// 已封账周期的日子不在影响面里，不会被重算。</summary>
public class StatutoryCalendarAutoFiller : ITransientDependency
{
    private readonly StatutoryCalendarAutoFillManager _manager;
    private readonly ConfigChangeRecalculationPlanner _planner;
    private readonly IClosedPeriodGuard _closed;
    private readonly ILogger<StatutoryCalendarAutoFiller> _logger;

    public StatutoryCalendarAutoFiller(StatutoryCalendarAutoFillManager manager, ConfigChangeRecalculationPlanner planner, IClosedPeriodGuard closed,
        ILogger<StatutoryCalendarAutoFiller> logger)
    {
        _manager = manager;
        _planner = planner;
        _closed = closed;
        _logger = logger;
    }

    [UnitOfWork]
    public virtual async Task<StatutoryCalendarAutoFillReport> FillAsync(StatutoryHolidayYear published, CancellationToken cancellationToken = default)
    {
        var result = await _manager.FillAsync(published, cancellationToken);
        if (result.Calendar == null || result.ChangedDates.Count == 0)
            return new StatutoryCalendarAutoFillReport(result.Outcome, []);

        var impact = await _planner.ImpactOfCalendarAsync(result.Calendar, result.ChangedDates);
        var skipped = await _planner.RecalculateAsync(impact, cancellationToken);
        await LogClosedDatesAsync(published.Year, result.ChangedDates);
        foreach (var period in skipped)
            _logger.LogWarning("自动填入 {Year} 年默认日历后，周期 {Code} 未能入队重算（{Reason}），需要人工重算",
                published.Year, period.PeriodCode, period.Reason);
        return new StatutoryCalendarAutoFillReport(result.Outcome, skipped);
    }

    /// <summary>已封账周期里的日子不重算（影响面已把它们排除），记一笔让人知道那几天的结果仍按旧日历算的。</summary>
    private async Task LogClosedDatesAsync(int year, IReadOnlyList<DateOnly> dates)
    {
        var closed = await _closed.GetClosedRangesAsync(dates.Min(), dates.Max());
        var count = dates.Count(closed.Covers);
        if (count > 0)
            _logger.LogInformation("自动填入 {Year} 年默认日历后，有 {Count} 天落在已封账周期（{Periods}），不重算",
                year, count, string.Join("、", closed.Select(r => r.Code)));
    }
}
