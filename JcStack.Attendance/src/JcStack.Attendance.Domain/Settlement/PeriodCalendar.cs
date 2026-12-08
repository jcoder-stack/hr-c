using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Volo.Abp;

namespace JcStack.Attendance.Settlement;

public sealed record PeriodRange(string Code, DateOnly From, DateOnly To);

/// <summary>结算周期从「周期起始日」派生：起始日落在月内（2 月不足时取月末），周期代码取结束日所在年月。</summary>
public static class PeriodCalendar
{
    public static PeriodRange Derive(DateOnly anyDate, int startDay)
    {
        var from = StartOfMonthPeriod(anyDate.Year, anyDate.Month, startDay);
        if (anyDate < from) from = StartOfMonthPeriod(anyDate.AddMonths(-1).Year, anyDate.AddMonths(-1).Month, startDay);
        return Build(from, startDay);
    }

    public static PeriodRange Next(PeriodRange current, int startDay) => Build(current.To.AddDays(1), startDay);

    public static (int Year, int Month) Parse(string code)
    {
        if (!DateTime.TryParseExact(code, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw new BusinessException(AttendanceErrorCodes.PeriodNotFound).WithData("Code", code);
        return (d.Year, d.Month);
    }

    /// <summary>落在区间里的周期：库里登记过的用登记值，没登记的按周期起始日推。</summary>
    public static IEnumerable<PeriodRange> Slice(DateOnly from, DateOnly to, IReadOnlyList<PeriodRange> stored, int startDay)
    {
        var cursor = from;
        while (cursor <= to)
        {
            var period = stored.FirstOrDefault(p => p.From <= cursor && cursor <= p.To) ?? Derive(cursor, startDay);
            yield return period;
            cursor = period.To.AddDays(1);
        }
    }

    private static PeriodRange Build(DateOnly from, int startDay)
    {
        var nextMonth = from.AddMonths(1);
        var to = StartOfMonthPeriod(nextMonth.Year, nextMonth.Month, startDay).AddDays(-1);
        return new PeriodRange(to.ToString("yyyy-MM", CultureInfo.InvariantCulture), from, to);
    }

    private static DateOnly StartOfMonthPeriod(int year, int month, int startDay)
        => new(year, month, Math.Min(startDay, DateTime.DaysInMonth(year, month)));
}
