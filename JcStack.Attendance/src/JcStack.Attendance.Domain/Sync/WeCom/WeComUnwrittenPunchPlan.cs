using System;
using System.Collections.Generic;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Sync;

public static class WeComUnwrittenPunchPlan
{
    /// <summary>要替换未写入卡的日子：查询起点所在当地日到 to，去掉已封账的；首日可能只查了半天，调用方按时刻替换。</summary>
    public static IReadOnlyList<DateOnly> Dates(DateTime fromUtc, DateOnly to, IReadOnlyList<ClosedRange> closed, TimeZoneInfo tz)
    {
        var dates = new List<DateOnly>();
        for (var day = LocalTime.ToLocalDate(fromUtc, tz); day <= to; day = day.AddDays(1))
            if (!closed.Covers(day)) dates.Add(day);
        return dates;
    }
}
