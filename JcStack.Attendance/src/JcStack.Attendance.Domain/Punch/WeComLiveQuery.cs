using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Sync;

namespace JcStack.Attendance.Punch;

/// <summary>【企微打卡记录】页签的实时查询范围、分片与结果整理；都是纯函数，不碰接口。</summary>
public static class WeComLiveQuery
{
    /// <summary>企微单次查询的天数上限。</summary>
    public const int MaxWindowDays = 30;

    /// <summary>周期开始日到周期结束日与今天取较早者；周期还没开始返回 null。</summary>
    public static (DateOnly From, DateOnly To)? Range(DateOnly periodFrom, DateOnly periodTo, DateOnly today)
    {
        if (periodFrom > today) return null;
        return (periodFrom, periodTo < today ? periodTo : today);
    }

    public static IReadOnlyList<(DateTime FromUtc, DateTime ToUtc)> ReportSegments(DateOnly from, DateOnly to, TimeZoneInfo zone)
        => WeComSyncWindow.SplitByLocalDays(from, to, MaxWindowDays, zone);

    /// <summary>打卡终点放宽到结束日次日，夜班在结束日的下班卡才不丢。</summary>
    public static IReadOnlyList<(DateTime FromUtc, DateTime ToUtc)> PunchSegments(DateOnly from, DateOnly to, TimeZoneInfo zone)
        => WeComSyncWindow.SplitByLocalDays(from, to.AddDays(1), MaxWindowDays, zone);

    /// <summary>分片边界上同一张卡可能出现两次，按整条记录去重（未打卡行的时刻是排班时刻，不同的卡可能同一时刻）。</summary>
    public static IReadOnlyList<WeComPunchDetail> MergePunches(IEnumerable<WeComPunchDetail> punches)
        => punches.Distinct().OrderBy(p => p.CheckinTimeUtc).ToList();

    /// <summary>日报查询起点比展示范围早一天：周期首日凌晨的下班卡要看前一天日报的跨零点班段才能归到前一天。</summary>
    public static DateOnly ReportFrom(DateOnly from) => from.AddDays(-1);

    /// <summary>日报接口的终点是闭区间：查到下一段零点时，那一天既在本段也在下一段，末段还会多出范围外的一天。</summary>
    public static IReadOnlyList<WeComDayReport> MergeReports(IEnumerable<WeComDayReport> reports, DateOnly from, DateOnly to, TimeZoneInfo zone)
        => reports
            .Select(r => (Report: r, Day: DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(r.Date, DateTimeKind.Utc), zone))))
            .Where(x => x.Day >= from && x.Day <= to)
            .GroupBy(x => x.Day)
            .OrderBy(g => g.Key)
            .Select(g => g.First().Report)
            .ToList();

    /// <summary>放宽终点多取的卡，归属日落在范围外的丢掉。</summary>
    public static WeComRawTable KeepDays(WeComRawTable table, DateOnly from, DateOnly to)
        => table with { Rows = table.Rows.Where(r => r.Date >= from && r.Date <= to).ToList() };
}
