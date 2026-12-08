using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Periods;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Sync;

/// <summary>一段重算；EmployeeIds 为空表示区间内在职的所有人。</summary>
public sealed record RecalculationTarget(DateOnly From, DateOnly To, IReadOnlyList<Guid>? EmployeeIds);

/// <summary>周期全量同步的假勤范围：日子与 [From, To] 有交集的单写入，单号按提交时间列 [ListFromUtc, ListToUtc)。</summary>
public sealed record PeriodApprovalWindow(DateOnly From, DateOnly To, DateTime ListFromUtc, DateTime ListToUtc);

/// <summary>企微同步的时间窗口与请求切分：接口按天数和人数限量，调用方负责切段。</summary>
public static class WeComSyncWindow
{
    /// <summary>[from, to) 切成不超过 maxDays 天的段。</summary>
    public static IReadOnlyList<(DateTime FromUtc, DateTime ToUtc)> Split(DateTime fromUtc, DateTime toUtc, int maxDays)
    {
        var segments = new List<(DateTime, DateTime)>();
        for (var start = fromUtc; start < toUtc; start = start.AddDays(maxDays))
        {
            var end = start.AddDays(maxDays);
            segments.Add((start, end < toUtc ? end : toUtc));
        }
        return segments;
    }

    /// <summary>打卡窗口起点：水位往前 1 天；没有水位时取 SyncFrom 当地零点。手动指定 from 时用它（不早于 SyncFrom）。</summary>
    /// <remarks>重叠 1 天是为了不漏掉上次同步边界上的打卡；SyncFrom 之前的数据归 Excel 导入，任何来源都不越过它。</remarks>
    public static DateTime PunchFrom(DateTime? syncedUntilUtc, DateOnly syncFrom, DateOnly? manualFrom, TimeZoneInfo tz)
    {
        var floor = LocalTime.ToUtc(syncFrom, TimeSpan.Zero, tz);
        var from = manualFrom is { } manual
            ? LocalTime.ToUtc(manual, TimeSpan.Zero, tz)
            : syncedUntilUtc?.AddDays(-1) ?? floor;
        return from < floor ? floor : from;
    }

    /// <summary>审批单号按提交时间列的回看天数：审批状态在提交后还会变，最近这段每次都重列重查。</summary>
    public const int ApprovalLookbackDays = 31;

    /// <summary>
    /// 审批列表起点：首次同步（无审批水位）从开始同步日、手动指定 from 时从那一天，各往前一个窗口（当地零点）起；
    /// 否则取「现在往前 31 天」与「审批水位往前 1 天」中较早的一个；都不早于 SyncFrom。
    /// </summary>
    /// <remarks>同步停过一阵（可信 IP 失效、密钥轮换、审批这一步一直失败）时，只看最近 31 天会把停摆期间提交的单永远漏掉。</remarks>
    public static DateTime ApprovalFrom(DateTime? approvalSyncedUntilUtc, DateOnly syncFrom, DateOnly? manualFrom, DateTime nowUtc, TimeZoneInfo tz)
    {
        // 审批按提交时间列：开始同步前提交、日子落在开始同步之后的单（如月底请下月初的假）也要拉到，
        // 所以列表再往前看一个窗口；日子全在开始同步之前的单由调用方丢掉
        var floor = LocalTime.ToUtc(syncFrom.AddDays(-ApprovalLookbackDays), TimeSpan.Zero, tz);
        DateTime from;
        // 手动补拉的是「日子」落在范围里的单，列表按提交时间：范围开始前提交的单（如月底请下月初的假）也要拉到
        if (manualFrom is { } manual) from = LocalTime.ToUtc(manual.AddDays(-ApprovalLookbackDays), TimeSpan.Zero, tz);
        else if (approvalSyncedUntilUtc is not { } watermark) from = floor;
        else
        {
            var lookback = nowUtc.AddDays(-ApprovalLookbackDays);
            var resume = watermark.AddDays(-1);
            from = resume < lookback ? resume : lookback;
        }
        return from < floor ? floor : from;
    }

    /// <summary>
    /// 按租户本地日期切段：每段起止都是当地零点，终点是最后一天的次日零点，每段不超过 maxDays 天。
    /// 日报接口按「0 点时间戳」取整天，任意时刻会让首尾那天的规则快照取不全。
    /// </summary>
    public static IReadOnlyList<(DateTime FromUtc, DateTime ToUtc)> SplitByLocalDays(DateOnly fromDate, DateOnly toDate, int maxDays, TimeZoneInfo tz)
    {
        var segments = new List<(DateTime, DateTime)>();
        var endExclusive = toDate.AddDays(1);
        for (var start = fromDate; start < endExclusive; start = start.AddDays(maxDays))
        {
            var end = start.AddDays(maxDays);
            if (end > endExclusive) end = endExclusive;
            segments.Add((LocalTime.ToUtc(start, TimeSpan.Zero, tz), LocalTime.ToUtc(end, TimeSpan.Zero, tz)));
        }
        return segments;
    }

    /// <summary>
    /// 周期全量同步的假勤范围：周期起点往前 N 个月的月初，到周期终点往后 N 个月的月底；日子与这段有交集的单才写入。
    /// 列表按提交时间取这段，不晚于现在，也不早于开始同步日往前一个窗口：更早提交的单几乎都整段落在开始同步之前，逐张查完也是丢掉。
    /// N 为 0 时就是周期所在的月份。
    /// </summary>
    /// <param name="syncFrom">开始同步日期；还没配置时为空，只算范围本身时用得到。</param>
    public static PeriodApprovalWindow ForPeriodApprovals(DateOnly periodFrom, DateOnly periodTo, int monthsAround, DateOnly? syncFrom, DateTime nowUtc, TimeZoneInfo tz)
    {
        var start = periodFrom.AddMonths(-monthsAround);
        var end = periodTo.AddMonths(monthsAround);
        var from = new DateOnly(start.Year, start.Month, 1);
        var nextMonth = new DateOnly(end.Year, end.Month, 1).AddMonths(1);
        var listTo = LocalTime.ToUtc(nextMonth, TimeSpan.Zero, tz);
        var listFrom = LocalTime.ToUtc(from, TimeSpan.Zero, tz);
        if (syncFrom is { } first && LocalTime.ToUtc(first.AddDays(-ApprovalLookbackDays), TimeSpan.Zero, tz) is var floor && floor > listFrom) listFrom = floor;
        return new PeriodApprovalWindow(from, nextMonth.AddDays(-1), listFrom, listTo < nowUtc ? listTo : nowUtc);
    }

    /// <summary>
    /// 这次变化的单子落到、但没被重算到的周期：全量同步只重算正在看的周期。
    /// 已封账的数据导入时已被跳过，还没开始的周期也没有结果可算，都不用提示。
    /// </summary>
    public static IReadOnlyList<AttendancePeriod> OtherPeriodsChanged(IEnumerable<AttendancePeriod> periods,
        IReadOnlyCollection<(DateOnly From, DateOnly To)> changed, (DateOnly From, DateOnly To) viewed, DateOnly today)
        => periods.Where(p => !p.IsClosed && p.DateFrom <= today && (p.DateFrom > viewed.To || p.DateTo < viewed.From)
                && changed.Any(c => c.From <= p.DateTo && c.To >= p.DateFrom))
            .OrderBy(p => p.DateFrom)
            .ToList();

    /// <summary>
    /// 重算区间：有变化的日期区间并起来，去掉已封账的部分，再按 maxDays 切段。
    /// 封账周期里的数据导入时已被跳过，那里不需要也不允许重算。
    /// </summary>
    public static IReadOnlyList<(DateOnly From, DateOnly To)> RecalculationSegments(
        IReadOnlyCollection<(DateOnly From, DateOnly To)> changed, IReadOnlyList<ClosedRange> closed, int maxDays)
        => Subtract(changed, closed.Select(c => (c.From, c.To)).ToList(), maxDays);

    /// <summary>
    /// 一次同步要发起的重算：整体同步时全员算 <paramref name="everyone"/> 这几天（缺勤、窗口刚关闭的日子不会出现在任何变化里），
    /// 其余变化按「哪些人 × 哪几天」各算各的，落在全员区间里的部分不再单算。都去掉已封账的日子，按 maxDays 切段。
    /// </summary>
    /// <remarks>
    /// 变化按日期切成互不重叠的小段，每段只带当天真有变化的人：几批变化的人和日期不交叉相乘，
    /// 同一次同步发起的重算之间也不重叠（重叠的重算会被拒绝）。
    /// </remarks>
    public static IReadOnlyList<RecalculationTarget> RecalculationTargets(
        IReadOnlyCollection<(IReadOnlyCollection<Guid> EmployeeIds, DateOnly From, DateOnly To)> changes,
        (DateOnly From, DateOnly To)? everyone, IReadOnlyList<ClosedRange> closed, int maxDays)
    {
        var excluded = closed.Select(c => (c.From, c.To)).ToList();
        var targets = new List<RecalculationTarget>();
        if (everyone is { } all && all.From <= all.To)
        {
            targets.AddRange(Subtract(new[] { all }, excluded, maxDays).Select(s => new RecalculationTarget(s.From, s.To, null)));
            excluded.Add(all);
        }

        var bounds = changes.SelectMany(c => new[] { c.From, c.To.AddDays(1) }).Distinct().Order().ToList();
        var pieces = new List<(DateOnly From, DateOnly To, HashSet<Guid> EmployeeIds)>();
        for (var i = 0; i < bounds.Count - 1; i++)
        {
            var (from, to) = (bounds[i], bounds[i + 1].AddDays(-1));
            var ids = changes.Where(c => c.From <= from && c.To >= to).SelectMany(c => c.EmployeeIds).ToHashSet();
            if (ids.Count == 0) continue;
            if (pieces.Count > 0 && pieces[^1].To.AddDays(1) == from && pieces[^1].EmployeeIds.SetEquals(ids))
                pieces[^1] = (pieces[^1].From, to, pieces[^1].EmployeeIds);
            else
                pieces.Add((from, to, ids));
        }
        foreach (var piece in pieces)
        {
            var ids = piece.EmployeeIds.Order().ToList();
            targets.AddRange(Subtract(new[] { (piece.From, piece.To) }, excluded, maxDays).Select(s => new RecalculationTarget(s.From, s.To, ids)));
        }
        return targets;
    }

    private static IReadOnlyList<(DateOnly From, DateOnly To)> Subtract(
        IReadOnlyCollection<(DateOnly From, DateOnly To)> ranges, IReadOnlyList<(DateOnly From, DateOnly To)> excluded, int maxDays)
    {
        var merged = new List<(DateOnly From, DateOnly To)>();
        foreach (var r in ranges.OrderBy(r => r.From))
        {
            if (merged.Count > 0 && r.From <= merged[^1].To.AddDays(1))
                merged[^1] = (merged[^1].From, r.To > merged[^1].To ? r.To : merged[^1].To);
            else
                merged.Add(r);
        }

        var segments = new List<(DateOnly, DateOnly)>();
        foreach (var (from, to) in merged)
        {
            var start = from;
            foreach (var c in excluded.Where(c => c.From <= to && c.To >= from).OrderBy(c => c.From))
            {
                if (c.From > start) AddSplit(segments, start, c.From.AddDays(-1), maxDays);
                if (c.To >= start) start = c.To == DateOnly.MaxValue ? DateOnly.MaxValue : c.To.AddDays(1);
            }
            if (start <= to && start != DateOnly.MaxValue) AddSplit(segments, start, to, maxDays);
        }
        return segments;
    }

    private static void AddSplit(List<(DateOnly, DateOnly)> segments, DateOnly from, DateOnly to, int maxDays)
    {
        for (var start = from; start <= to; start = start.AddDays(maxDays))
        {
            var end = start.AddDays(maxDays - 1);
            segments.Add((start, end < to ? end : to));
        }
    }

    public static IEnumerable<IReadOnlyList<string>> Chunk(IReadOnlyList<string> accounts, int size = 100)
        => accounts.Chunk(size);
}
