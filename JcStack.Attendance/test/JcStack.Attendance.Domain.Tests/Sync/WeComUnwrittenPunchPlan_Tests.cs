using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Timing;
using Shouldly;
using Xunit;

namespace JcStack.Attendance.Sync;

public class WeComUnwrittenPunchPlan_Tests
{
    private static readonly TimeZoneInfo Tz = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    private static DateOnly Jan(int day) => new(2026, 1, day);

    /// <summary>查询从 1 月 5 日某时刻（当地）起、到 8 日止；封账写起止日。</summary>
    [Theory]
    [InlineData("00:00", null, null, new[] { 5, 6, 7, 8 })]
    // 首日只查了半天也算：这天按时刻替换，查询起点之前的不动
    [InlineData("10:30", null, null, new[] { 5, 6, 7, 8 })]
    // 已封账的日子不动
    [InlineData("00:00", 1, 6, new[] { 7, 8 })]
    [InlineData("00:00", 8, 31, new[] { 5, 6, 7 })]
    [InlineData("00:00", 1, 31, new int[0])]
    public void Queried_days_outside_closed_periods_can_be_replaced(string fromTime, int? closedFrom, int? closedTo, int[] expected)
    {
        var fromUtc = LocalTime.ToUtc(Jan(5), TimeSpan.Parse(fromTime), Tz);
        var closed = closedFrom is { } f ? new List<ClosedRange> { new(Jan(f), Jan(closedTo!.Value), "2026-01") } : new List<ClosedRange>();

        WeComUnwrittenPunchPlan.Dates(fromUtc, Jan(8), closed, Tz).ShouldBe(expected.Select(Jan));
    }
}
