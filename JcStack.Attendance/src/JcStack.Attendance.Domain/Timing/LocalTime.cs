using System;

namespace JcStack.Attendance.Timing;

/// <summary>租户本地时间与 UTC 之间的唯一换算点。</summary>
public static class LocalTime
{
    private const int MaxDstGapAdvanceMinutes = 180;

    public static DateTime ToUtc(DateTime local, TimeZoneInfo tz)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        // DST 春进落在被跳过的那段时逐分钟前推到下一个有效时刻；按分钟而非整点步进，
        // 是因为有些时区的夏令时偏移量不是整小时（如 30 分钟），整点步进可能越过唯一的有效时刻
        var advanced = 0;
        while (tz.IsInvalidTime(unspecified))
        {
            if (++advanced > MaxDstGapAdvanceMinutes)
                throw new ArgumentException($"时区 {tz.Id} 的本地时刻 {local:O} 前推 {MaxDstGapAdvanceMinutes} 分钟仍处于 DST 空隙中。", nameof(local));
            unspecified = unspecified.AddMinutes(1);
        }
        return TimeZoneInfo.ConvertTimeToUtc(unspecified, tz);
    }

    public static DateTime ToUtc(DateOnly date, TimeSpan time, TimeZoneInfo tz)
        => ToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified).Add(time), tz);

    public static DateOnly ToLocalDate(DateTime utc, TimeZoneInfo tz)
        => DateOnly.FromDateTime(ToLocal(utc, tz));

    public static DateTime ToLocal(DateTime utc, TimeZoneInfo tz)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), tz);
}
