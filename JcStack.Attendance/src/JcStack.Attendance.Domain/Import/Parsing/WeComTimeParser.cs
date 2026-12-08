using System;
using System.Globalization;
using System.Text.RegularExpressions;
using JcStack.Attendance.Request;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Import.Parsing;

/// <summary>企微导出文本 → 值。文件里全部是租户本地时间，只有 ToUtc 一处做时区转换。</summary>
public static class WeComTimeParser
{
    private static readonly Regex DateRx = new(@"^\s*(\d{4})[/-](\d{1,2})[/-](\d{1,2})", RegexOptions.Compiled);
    private static readonly Regex DateTimeRx = new(@"^\s*(\d{4})[/-](\d{1,2})[/-](\d{1,2})\s+(\d{1,2}):(\d{2})(?::(\d{2}))?\s*$", RegexOptions.Compiled);
    private static readonly Regex ClockRx = new(@"^\s*(次日)?(\d{1,2}):(\d{2})\s*$", RegexOptions.Compiled);
    private static readonly Regex HalfDayRx = new(@"^\s*(\d{4})[/-](\d{1,2})[/-](\d{1,2})\s+(上午|下午)\s*$", RegexOptions.Compiled);
    private static readonly Regex DurationRx = new(@"^\s*(\d+(?:\.\d+)?)\s*(小时|天)\s*$", RegexOptions.Compiled);
    private static readonly Regex UtcRx = new(@"\(UTC([+-]\d{1,2})\)", RegexOptions.Compiled);

    public static bool TryParseDate(string? text, out DateOnly date)
    {
        date = default;
        var m = text == null ? null : DateRx.Match(text);
        if (m == null || !m.Success) return false;
        return TryMakeDate(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, out date);
    }

    public static bool TryParseDateTime(string? text, out DateTime local)
    {
        local = default;
        var m = text == null ? null : DateTimeRx.Match(text);
        if (m == null || !m.Success || !TryMakeDate(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, out var date)) return false;
        var h = int.Parse(m.Groups[4].Value); var mi = int.Parse(m.Groups[5].Value); var s = m.Groups[6].Success ? int.Parse(m.Groups[6].Value) : 0;
        if (h > 23 || mi > 59 || s > 59) return false;
        local = date.ToDateTime(new TimeOnly(h, mi, s), DateTimeKind.Unspecified);
        return true;
    }

    public static bool TryParseClock(string? text, out TimeSpan time, out bool nextDay)
    {
        time = default; nextDay = false;
        var m = text == null ? null : ClockRx.Match(text);
        if (m == null || !m.Success) return false;
        var h = int.Parse(m.Groups[2].Value); var mi = int.Parse(m.Groups[3].Value);
        if (h > 23 || mi > 59) return false;
        time = new TimeSpan(h, mi, 0); nextDay = m.Groups[1].Success;
        return true;
    }

    public static bool TryParseHalfDay(string? text, out DateOnly date, out DayPart part)
    {
        date = default; part = default;
        var m = text == null ? null : HalfDayRx.Match(text);
        if (m == null || !m.Success || !TryMakeDate(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, out date)) return false;
        part = m.Groups[4].Value == "上午" ? DayPart.Morning : DayPart.Afternoon;
        return true;
    }

    public static bool TryParseDuration(string? text, out decimal value, out DurationUnit unit)
    {
        value = 0; unit = default;
        var m = text == null ? null : DurationRx.Match(text);
        if (m == null || !m.Success) return false;
        value = decimal.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        unit = m.Groups[2].Value == "天" ? DurationUnit.Days : DurationUnit.Hours;
        return true;
    }

    public static bool TryParseApprovalStatus(string? text, out WeComApprovalStatus status)
    {
        switch (text?.Trim())
        {
            case "已通过": status = WeComApprovalStatus.Approved; return true;
            case "已撤销": status = WeComApprovalStatus.Revoked; return true;
            case "通过后撤销": status = WeComApprovalStatus.RevokedAfterApproval; return true;
            case "已驳回": status = WeComApprovalStatus.Rejected; return true;
            case "审批中": status = WeComApprovalStatus.Pending; return true;
            default: status = default; return false;
        }
    }

    public static int? ParseUtcOffsetHours(string? text)
    {
        var m = text == null ? null : UtcRx.Match(text);
        return m != null && m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    public static DateTime ToUtc(DateTime local, TimeZoneInfo tz)
        => LocalTime.ToUtc(local, tz);

    public static DateTime ToUtc(DateOnly date, TimeSpan time, TimeZoneInfo tz)
        => LocalTime.ToUtc(date, time, tz);

    public static DateOnly ToLocalDate(DateTime utc, TimeZoneInfo tz)
        => LocalTime.ToLocalDate(utc, tz);

    private static bool TryMakeDate(string y, string m, string d, out DateOnly date)
    {
        date = default;
        if (!int.TryParse(y, out var yy) || !int.TryParse(m, out var mm) || !int.TryParse(d, out var dd)) return false;
        if (mm is < 1 or > 12 || dd < 1 || dd > DateTime.DaysInMonth(yy, mm)) return false;
        date = new DateOnly(yy, mm, dd);
        return true;
    }
}
