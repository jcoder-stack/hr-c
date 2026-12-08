using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Periods;

/// <summary>已封账周期的日期区间；ClosedAtUtc 为封账时刻，回滚守卫用它区分「先导入后封账」与「先封账后导入」。</summary>
public sealed record ClosedRange(DateOnly From, DateOnly To, string Code, DateTime? ClosedAtUtc = null);

public static class ClosedRangeExtensions
{
    public static bool Covers(this IReadOnlyList<ClosedRange> ranges, DateOnly date) => ranges.Any(r => date >= r.From && date <= r.To);
    public static IEnumerable<ClosedRange> Intersecting(this IReadOnlyList<ClosedRange> ranges, DateOnly from, DateOnly to) => ranges.Where(r => r.From <= to && r.To >= from);
    public static ClosedRange? FirstIntersecting(this IReadOnlyList<ClosedRange> ranges, DateOnly from, DateOnly to) => ranges.Intersecting(from, to).FirstOrDefault();
    /// <summary>整段 [from, to] 落在同一个已封周期内时返回该周期；只碰到边缘或横跨多个周期都返回 null。</summary>
    public static ClosedRange? Contains(this IReadOnlyList<ClosedRange> ranges, DateOnly from, DateOnly to) => ranges.FirstOrDefault(r => r.From <= from && r.To >= to);

    /// <summary>把首尾相接或重叠的区间并成一段。一段跨两个连续已封周期的区间逐个比对时哪个都装不下，合并后才能判断它整段已封。</summary>
    public static List<ClosedRange> MergeContiguous(this IEnumerable<ClosedRange> ranges)
    {
        var merged = new List<ClosedRange>();
        foreach (var r in ranges.OrderBy(r => r.From))
        {
            var last = merged.Count > 0 ? merged[^1] : null;
            if (last != null && (last.To == DateOnly.MaxValue || r.From <= last.To.AddDays(1)))
                merged[^1] = last with { To = r.To > last.To ? r.To : last.To };
            else
                merged.Add(r);
        }
        return merged;
    }
}
