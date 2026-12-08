using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Policy;

/// <summary>配置改动的影响面：保存前用来给 HR 看数字确认，保存后用来决定重算哪些周期。
/// 重算按结算周期逐个入队，一个周期一条 Run——周期是重算天然的粒度，工作台按周期看「最近重算」，失败了也只用重试那一个周期。
/// 某个周期入队不成不抛：配置已经保存成功，为一个可以重试的重算把它回滚掉是本末倒置。</summary>
public class ConfigChangeRecalculationPlanner : ITransientDependency
{
    private readonly RecalculationRunManager _runs;
    private readonly IAttendancePeriodRepository _periods;
    private readonly IAttendanceDayRepository _days;
    private readonly IClosedPeriodGuard _closed;
    private readonly IAttendanceGroupRepository _groups;
    private readonly ISettingProvider _settings;
    private readonly ILogger<ConfigChangeRecalculationPlanner> _logger;

    public ConfigChangeRecalculationPlanner(RecalculationRunManager runs, IAttendancePeriodRepository periods, IAttendanceDayRepository days, IClosedPeriodGuard closed,
        IAttendanceGroupRepository groups, ISettingProvider settings, ILogger<ConfigChangeRecalculationPlanner> logger)
    {
        _runs = runs; _periods = periods; _days = days; _closed = closed; _groups = groups; _settings = settings; _logger = logger;
    }

    /// <summary>只给一侧传 Id：另一侧传 null，否则会拿班次 id 去匹配考勤组列（或反过来），静默查出 0 天。
    /// 规则按版本生效，改一版只动这一版覆盖的日子，<paramref name="from"/> / <paramref name="to"/> 即这段区间，<paramref name="to"/> 为空表示一直到最后。</summary>
    public virtual async Task<CalculationImpact> ImpactOfAsync(Guid? attendanceGroupId, Guid? shiftId, DateOnly from, DateOnly? to)
    {
        var closed = await _closed.GetClosedRangesAsync(from, to ?? DateOnly.MaxValue);
        return await _days.GetCalculationImpactAsync(attendanceGroupId, shiftId, closed,
            from == DateOnly.MinValue ? null : from, to);
    }

    /// <summary>日历条目改动的影响面：改动日期范围内有一版用这本日历的考勤组，在改动日期上的日结果。
    /// 没绑日历的组按默认日历兜底，所以默认日历还覆盖它们；日结果记的是落库时的组，走租户默认组的员工也随之覆盖。
    /// 停用日历不参与排班，改了不影响任何人。</summary>
    public virtual async Task<CalculationImpact> ImpactOfCalendarAsync(HolidayCalendar calendar, IReadOnlyCollection<DateOnly> dates)
    {
        if (!calendar.IsActive || dates.Count == 0) return CalculationImpact.None;

        var groupIds = (await _groups.GetActiveListAsync())
            .Where(g => g.AnyVersionBetween(dates.Min(), dates.Max(),
                v => v.HolidayCalendarCode == calendar.Code || (calendar.IsDefault && v.HolidayCalendarCode == null)))
            .Select(g => g.Id).ToList();
        var closed = await _closed.GetClosedRangesAsync(dates.Min(), dates.Max());
        return await _days.GetCalculationImpactAsync(groupIds, dates, closed);
    }

    public virtual async Task<List<SkippedPeriodDto>> RecalculateAsync(CalculationImpact impact, CancellationToken cancellationToken = default)
    {
        var skipped = new List<SkippedPeriodDto>();
        if (impact.IsEmpty) return skipped;

        var startDay = await _settings.GetAsync<int>(AttendanceSettings.PeriodStartDay);
        var stored = (await _periods.GetListAsync(impact.From, impact.To, cancellationToken))
            .Select(p => new PeriodRange(p.Code, p.DateFrom, p.DateTo)).ToList();

        foreach (var period in PeriodCalendar.Slice(impact.From!.Value, impact.To!.Value, stored, startDay))
        {
            var from = period.From > impact.From.Value ? period.From : impact.From.Value;
            var to = period.To < impact.To.Value ? period.To : impact.To.Value;
            try
            {
                await _runs.StartAsync(from, to, impact.EmployeeIds);
            }
            catch (BusinessException ex)
            {
                // 区间重叠的活跃 Run、封账中——都是可重试的状态，不是这次保存的错
                _logger.LogInformation(ex, "Recalculation for period {Code} was not enqueued after a configuration change", period.Code);
                skipped.Add(new SkippedPeriodDto { PeriodCode = period.Code, Reason = ex.Code ?? nameof(BusinessException) });
            }
        }
        return skipped;
    }
}
