using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Periods;

namespace JcStack.Attendance.Sync;

/// <summary>按人同步后的重算范围：<see cref="From"/>～<see cref="To"/> 是要算的区间，<see cref="NotCovered"/> 是因超出上限没能算进去的日子。</summary>
public sealed record EmployeeRecalculationPlan(DateOnly From, DateOnly To, IReadOnlyList<(DateOnly From, DateOnly To)> NotCovered);

/// <summary>按人同步之后「这个人算没算」的判定与重算范围，都是不碰仓储的纯计算。</summary>
public static class EmployeeSyncRecalculation
{
    /// <summary>
    /// 同步写入的数据比他最新一条日结果还新，说明同步之后没有重算成功。
    /// 没有日行（人工核算，或从没核算过）不算待重算。
    /// </summary>
    public static bool IsPending(DateTime? lastSyncedAtUtc, DateTime? lastCalculatedAtUtc)
        => lastSyncedAtUtc is { } synced && lastCalculatedAtUtc is { } calculated && synced > calculated;

    /// <summary>
    /// 重算范围：同步周期，加上本次实际变化的审批落在周期外的日子——跨周期的假单两边的日结果都会变。
    /// 已封账的日子不算，也不超过今天；合并后超过 <paramref name="maxDays"/> 天时只算周期，把没算的日子报回去。
    /// </summary>
    /// <param name="changed">本次新增、更新或撤销的审批的真实日期区间；每个区间都与周期相交。</param>
    public static EmployeeRecalculationPlan PlanRange(DateOnly from, DateOnly to, IReadOnlyCollection<(DateOnly From, DateOnly To)> changed,
        DateOnly today, IReadOnlyList<ClosedRange> closed, int maxDays)
    {
        var ordered = closed.OrderBy(c => c.From).ToList();
        var lo = from;
        var hi = to;
        var wantedBefore = changed.Where(c => c.From < from).Select(c => c.From).DefaultIfEmpty(from).Min();
        if (wantedBefore < from)
        {
            var start = wantedBefore;
            foreach (var c in ordered)
                if (c.From < from && c.To >= start) start = c.To.AddDays(1);
            if (start < from) lo = start;
        }

        var wantedAfter = changed.Where(c => c.To > to).Select(c => c.To).DefaultIfEmpty(to).Max();
        if (wantedAfter > today) wantedAfter = today;
        if (wantedAfter > to)
        {
            var end = wantedAfter;
            foreach (var c in ordered)
                if (c.To > to && c.From <= end) end = c.From.AddDays(-1) < end ? c.From.AddDays(-1) : end;
            if (end > to) hi = end;
        }

        if (hi.DayNumber - lo.DayNumber + 1 <= maxDays) return new EmployeeRecalculationPlan(lo, hi, Array.Empty<(DateOnly, DateOnly)>());

        var left = new List<(DateOnly, DateOnly)>();
        if (lo < from) left.Add((lo, from.AddDays(-1)));
        if (hi > to) left.Add((to.AddDays(1), hi));
        return new EmployeeRecalculationPlan(from, to, left);
    }
}
