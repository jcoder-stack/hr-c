using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace JcStack.Attendance.Correction.BulkMakeup;

/// <summary>补卡表里时间与日期格子的认法。文字只认三种写法：「HH:mm」是这一天，「次日 HH:mm」是下一天，「yyyy-MM-dd HH:mm」只能是这一天或下一天；
/// 带秒的写法（HH:mm:ss）与 Excel 自己存成时间或日期时间的格子照同样解释。秒一律舍去，与企微和打卡导入截到分钟同一口径：进位会把 17:59:40 的卡变成 18:00。其他写法一律不认，不猜。</summary>
public static class BulkMakeupTime
{
    private static readonly Regex ClockPattern = new(@"^(\d{1,2}):(\d{2})(?::\d{2})?$", RegexOptions.Compiled);
    private static readonly Regex NextDay = new($@"^{BulkMakeupSheet.NextDay}\s*(\d{{1,2}}):(\d{{2}})(?::\d{{2}})?$", RegexOptions.Compiled);
    private static readonly Regex Full = new(@"^(\d{4})-(\d{2})-(\d{2})\s+(\d{1,2}):(\d{2})(?::\d{2})?$", RegexOptions.Compiled);

    /// <summary>Excel 的日期从 1899-12-30 起算，只存时间的格子日期部分落在 1900-01-01 之前。</summary>
    private static readonly DateTime ExcelEpochEnd = new(1900, 1, 1);

    /// <summary>认出的本地时刻；认不出返回 <see cref="BulkMakeupErrorKind.InvalidTime"/>，完整日期时间不是这一天或次日返回 <see cref="BulkMakeupErrorKind.TimeOutOfDay"/>。</summary>
    public static (DateTime? Local, BulkMakeupErrorKind? Error) Parse(object? value, DateOnly date)
    {
        switch (value)
        {
            case string text:
                return ParseText(text.Trim().Replace('：', ':'), date);
            case DateTime dt:
                return FromDateTime(dt, date);
            case TimeSpan ts:
                return ts >= TimeSpan.Zero && ts < TimeSpan.FromDays(1) ? (At(date, TruncateToMinute(ts)), null) : (null, BulkMakeupErrorKind.InvalidTime);
            case double or float or decimal or int or long:
            {
                var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (number < 0 || double.IsNaN(number) || double.IsInfinity(number)) return (null, BulkMakeupErrorKind.InvalidTime);
                if (number < 1) return (At(date, TruncateToMinute(TimeSpan.FromDays(number))), null);
                try { return FromDateTime(DateTime.FromOADate(number), date); }
                catch (ArgumentException) { return (null, BulkMakeupErrorKind.InvalidTime); }
            }
            default:
                return (null, BulkMakeupErrorKind.InvalidTime);
        }
    }

    /// <summary>日期格：「yyyy-MM-dd」文字、Excel 日期或日期序号。</summary>
    public static DateOnly? ParseDate(object? value) => value switch
    {
        string text when DateOnly.TryParseExact(text.Trim(), BulkMakeupSheet.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) => d,
        DateTime dt when dt.TimeOfDay == TimeSpan.Zero => DateOnly.FromDateTime(dt),
        double number when number >= 1 && number == Math.Floor(number) && number < 2958466 => DateOnly.FromDateTime(DateTime.FromOADate(number)),
        _ => null
    };

    private static (DateTime?, BulkMakeupErrorKind?) ParseText(string text, DateOnly date)
    {
        if (ClockPattern.Match(text) is { Success: true } t) return Clock(date, t.Groups[1].Value, t.Groups[2].Value);
        if (NextDay.Match(text) is { Success: true } n) return Clock(date.AddDays(1), n.Groups[1].Value, n.Groups[2].Value);
        if (Full.Match(text) is { Success: true } f)
        {
            if (!DateOnly.TryParseExact($"{f.Groups[1].Value}-{f.Groups[2].Value}-{f.Groups[3].Value}", BulkMakeupSheet.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return (null, BulkMakeupErrorKind.InvalidTime);
            var (local, error) = Clock(day, f.Groups[4].Value, f.Groups[5].Value);
            return error != null ? (null, error) : WithinDay(local!.Value, date);
        }
        return (null, BulkMakeupErrorKind.InvalidTime);
    }

    private static (DateTime?, BulkMakeupErrorKind?) FromDateTime(DateTime dt, DateOnly date)
    {
        if (dt < ExcelEpochEnd) return (At(date, TruncateToMinute(dt.TimeOfDay)), null);
        return WithinDay(dt.Date.Add(TruncateToMinute(dt.TimeOfDay)), date);
    }

    private static (DateTime?, BulkMakeupErrorKind?) WithinDay(DateTime local, DateOnly date)
    {
        var day = DateOnly.FromDateTime(local);
        return day == date || day == date.AddDays(1) ? (local, null) : (null, BulkMakeupErrorKind.TimeOutOfDay);
    }

    private static (DateTime?, BulkMakeupErrorKind?) Clock(DateOnly day, string hours, string minutes)
    {
        var h = int.Parse(hours, CultureInfo.InvariantCulture);
        var m = int.Parse(minutes, CultureInfo.InvariantCulture);
        return h > 23 || m > 59 ? (null, BulkMakeupErrorKind.InvalidTime) : (At(day, new TimeSpan(h, m, 0)), null);
    }

    /// <summary>先取到最近的整秒（Excel 存的是浮点天数，08:51 可能读成 08:50:59.9999），再舍去秒。</summary>
    private static TimeSpan TruncateToMinute(TimeSpan ts) => TimeSpan.FromMinutes(Math.Floor(Math.Round(ts.TotalSeconds) / 60));

    private static DateTime At(DateOnly day, TimeSpan time) => day.ToDateTime(TimeOnly.MinValue).Add(time);
}
