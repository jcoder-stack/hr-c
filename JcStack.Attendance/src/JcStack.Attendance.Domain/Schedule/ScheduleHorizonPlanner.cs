using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Schedule;

/// <summary>纯函数：算出地平线里还没生成的那些缺口，供工作者与测试共用，不接触任何基础设施。</summary>
public static class ScheduleHorizonPlanner
{
    // 分组数无上限时，一个人的配置问题（比如某条分配起效日填错）就能让全员每天陪着重排一遍；
    // 起点碎片化到这个数之后，拆组省下的行读取已抵不过每组各自重载一遍上下文的固定开销，退回单组更划算。
    private const int MaxGapGroups = 10;

    /// <summary>调用方须保证每个 <paramref name="windows"/> 的元素都落在 [窗口起点, <paramref name="horizonEnd"/>] 以内——
    /// 起点晚于 horizonEnd 的窗口不产生缺口（分组的 To 恒取 horizonEnd，起点不该反而晚于它）。
    /// <paramref name="coverage"/> 必须是按 [今天, horizonEnd] 查出来的，首日早于窗口起点才只可能是残留行。</summary>
    public static IReadOnlyCollection<ScheduleHorizonGap> FindGaps(
        DateOnly horizonEnd,
        IReadOnlyCollection<EmployeeScheduleWindow> windows,
        IReadOnlyCollection<EmployeeScheduleCoverage> coverage)
    {
        // 地平线月数被误配、或没有员工落在这段区间里，都没有缺口可判定
        if (windows.Count == 0) return Array.Empty<ScheduleHorizonGap>();

        var byEmployee = coverage.ToDictionary(c => c.EmployeeId);
        var starts = new List<(Guid EmployeeId, DateOnly Start)>();
        foreach (var window in windows)
        {
            var start = GapStart(window, byEmployee);
            // 起点晚于地平线末端不是缺口：分组的 To 恒取 horizonEnd，一个「起点在 To 之后」的区间没有意义
            if (start != null && start.Value <= horizonEnd) starts.Add((window.EmployeeId, start.Value));
        }

        if (starts.Count == 0) return Array.Empty<ScheduleHorizonGap>();

        // 按各人自己的缺口起点分组：起点不同的人不该被拖进同一段大区间陪跑
        var groups = starts
            .GroupBy(s => s.Start)
            .Select(g => new ScheduleHorizonGap(g.Key, horizonEnd, g.Select(s => s.EmployeeId).ToList()))
            .ToList();

        if (groups.Count <= MaxGapGroups) return groups;

        var earliest = starts.Min(s => s.Start);
        return new[] { new ScheduleHorizonGap(earliest, horizonEnd, starts.Select(s => s.EmployeeId).ToList()) };
    }

    private static DateOnly? GapStart(EmployeeScheduleWindow window, IReadOnlyDictionary<Guid, EmployeeScheduleCoverage> byEmployee)
    {
        DateOnly? start;
        if (!byEmployee.TryGetValue(window.EmployeeId, out var c))
        {
            start = window.From;
        }
        // 覆盖查询区间起点到首行之间整段没有行——首末之间的连续性比对看不到这一段，
        // 因为覆盖数据本身就是从窗口起点往后查的，首行晚于起点等价于起点到首行前一天都是空的
        else if (c.First > window.From)
        {
            start = window.From;
        }
        // 与「末日超出窗口终点」对称：窗口之前有行，说明窗口起点被改晚了而旧行没清；
        // 从首行重排，生成器对窗口外的日子解析不出决策，会把它们删掉
        else if (c.First < window.From)
        {
            start = c.First;
        }
        // 行数对不上首末跨度就说明中间断了。断在哪天这里看不出来，从首日整段重排是安全的：
        // 生成幂等，已经正确的日子只会被原样写回。
        else if (c.DayCount < c.Last.DayNumber - c.First.DayNumber + 1)
        {
            start = c.First;
        }
        // 覆盖伸到了窗口之外：窗口收窄（离职、分配提前到期）之后留下的多余行要靠一次重排删掉，
        // 生成器对窗口外的日子解析不出决策，会把它们清理干净
        else if (c.Last > window.To)
        {
            start = window.To.AddDays(1);
        }
        else
        {
            // 上界用这个员工自己的窗口终点，不是地平线末端——考勤组中途到期、分配到期都会让
            // 窗口比地平线短，窗口之外本来就不该有排班行
            start = c.Last < window.To ? c.Last.AddDays(1) : null;
        }

        return start;
    }
}
