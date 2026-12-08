using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Settlement;

namespace JcStack.Attendance.Import;

public sealed record PlannedPeriod(string Code, DateOnly From, DateOnly To, BulkImportPeriodSkip? Skip);

/// <summary>批量导入导完后要重算哪些周期：各批次数据区间涉及的周期整期重算，与 HR 手工点「全周期」等价。</summary>
public static class BulkImportPeriodPlanner
{
    public static IReadOnlyList<PlannedPeriod> Plan(IEnumerable<(DateOnly From, DateOnly To)> ranges, IReadOnlyList<PeriodRange> stored,
        IReadOnlyList<ClosedRange> closed, int startDay, DateOnly today)
    {
        var periods = new Dictionary<string, PeriodRange>();
        foreach (var (from, to) in ranges)
            foreach (var p in PeriodCalendar.Slice(from, to, stored, startDay))
                periods.TryAdd(p.Code, p);

        return periods.Values.OrderBy(p => p.From)
            .Select(p => new PlannedPeriod(p.Code, p.From, p.To,
                closed.Any(c => c.Code == p.Code) ? BulkImportPeriodSkip.Closed
                // 还没开始的期没有任何一天可算，审批里有下个月的请假时会碰到
                : p.From > today ? BulkImportPeriodSkip.NotStarted
                : null))
            .ToList();
    }
}
