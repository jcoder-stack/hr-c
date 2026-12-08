using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Settlement;

/// <summary>一人一个月进统计的数字，取自周期汇总行；出勤率分子分母由调用方按这个人所在那张 HR 版式表算好传入。</summary>
/// <param name="Month">0 是所选的最后一个月，1 是它的上一个月，依此类推。</param>
/// <param name="Manual">人工核算的人没有日结果，不进出勤率的分子分母，其余数字为 0。</param>
public sealed record StatisticsEntry(int Month, Guid EmployeeId, string? Department, PayType? PayType, bool Manual,
    decimal RateNumerator, int RateDenominator, int LateCount, int LateMinutes, int EarlyLeaveCount, int MissingCount, decimal AbsentDays);

public sealed record StatisticsPerson(Guid EmployeeId, string? Department, PayType? PayType,
    decimal RateNumerator, int RateDenominator, int LateCount, int LateMinutes, int EarlyLeaveCount, int MissingCount, decimal AbsentDays,
    IReadOnlyList<int?> LateByMonth)
{
    /// <summary>分母为 0（全月人工核算或没有应出勤）时没有出勤率。</summary>
    public decimal? Rate => RateDenominator == 0 ? null : RateNumerator / RateDenominator;
}

/// <param name="Department">没有部门的人归在部门为空的一行；合计行也为空，靠 <paramref name="IsTotal"/> 区分。</param>
/// <param name="PreviousLateCount">只看一个月时为上一个月的迟到人次（上一个月不在数据里为空）；看多个月时为空。</param>
public sealed record StatisticsDepartment(string? Department, bool IsTotal, int Headcount, decimal RateNumerator, int RateDenominator,
    int LateCount, int? PreviousLateCount, int LateEmployees, int EarlyLeaveCount, int MissingCount, decimal AbsentDays)
{
    public decimal? Rate => RateDenominator == 0 ? null : RateNumerator / RateDenominator;
}

/// <summary>考勤统计的聚合：只相加与计数，不设任何阈值，「经常迟到」怎么划线由 HR 在页面上自己定。</summary>
public static class AttendanceStatistics
{
    /// <param name="months">所选月份数：Month 小于它的条目进合计，其余条目只用于近几个月的迟到走势与「较上月」。</param>
    /// <param name="trendMonths">每人逐月迟到次数列几个月，从早到晚排；没有汇总行的月份为空。</param>
    public static IReadOnlyList<StatisticsPerson> People(IReadOnlyCollection<StatisticsEntry> entries, int months, int trendMonths)
    {
        Guard(months, trendMonths);
        return entries.GroupBy(e => e.EmployeeId).Select(g =>
        {
            var chosen = g.Where(e => e.Month < months).ToList();
            if (chosen.Count == 0) return null;
            // 部门与计薪方式取所选最近一个月的：跨月调了部门的人按现在所在部门统计
            var latest = chosen.MinBy(e => e.Month)!;
            var trend = Enumerable.Range(0, trendMonths).Reverse()
                .Select(m => g.Where(e => e.Month == m).Select(e => (int?)e.LateCount).FirstOrDefault()).ToList();
            var counted = chosen.Where(e => !e.Manual).ToList();
            return new StatisticsPerson(g.Key, latest.Department, latest.PayType,
                counted.Sum(e => e.RateNumerator), counted.Sum(e => e.RateDenominator),
                chosen.Sum(e => e.LateCount), chosen.Sum(e => e.LateMinutes), chosen.Sum(e => e.EarlyLeaveCount), chosen.Sum(e => e.MissingCount), chosen.Sum(e => e.AbsentDays),
                trend);
        }).OfType<StatisticsPerson>().ToList();
    }

    /// <summary>部门出勤率 = 部门里每人分子之和 ÷ 分母之和，不取个人出勤率的平均；人员按所选最近一个月所在部门归。</summary>
    /// <returns>各部门按名称排序，最后一行是合计。</returns>
    public static IReadOnlyList<StatisticsDepartment> Departments(IReadOnlyCollection<StatisticsEntry> entries, int months)
    {
        Guard(months, months);
        var people = People(entries, months, months);
        var previous = months == 1
            ? entries.Where(e => e.Month == 1).GroupBy(e => e.EmployeeId).ToDictionary(g => g.Key, g => g.Sum(e => e.LateCount))
            : null;
        var hasPrevious = previous is { Count: > 0 };

        StatisticsDepartment Row(string? name, bool total, IReadOnlyCollection<StatisticsPerson> group) => new(name, total, group.Count,
            group.Sum(p => p.RateNumerator), group.Sum(p => p.RateDenominator), group.Sum(p => p.LateCount),
            hasPrevious ? group.Sum(p => previous!.GetValueOrDefault(p.EmployeeId)) : null,
            group.Count(p => p.LateCount > 0), group.Sum(p => p.EarlyLeaveCount), group.Sum(p => p.MissingCount), group.Sum(p => p.AbsentDays));

        return people.GroupBy(p => p.Department ?? string.Empty)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Row(g.Key.Length == 0 ? null : g.Key, false, g.ToList()))
            .Append(Row(null, true, people))
            .ToList();
    }

    private static void Guard(int months, int trendMonths)
    {
        if (months < 1) throw new ArgumentOutOfRangeException(nameof(months), months, "months must be positive.");
        if (trendMonths < 1) throw new ArgumentOutOfRangeException(nameof(trendMonths), trendMonths, "trendMonths must be positive.");
    }
}
