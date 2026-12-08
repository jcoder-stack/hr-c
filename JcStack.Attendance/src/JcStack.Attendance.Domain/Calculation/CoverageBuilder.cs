using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

public static class CoverageBuilder
{
    /// <summary>申请落到当日的覆盖。<see cref="Coverage.ByRequest"/> 是申请本身的时段，供折算时长；
    /// 三类合并区间用于判迟到、早退、旷工，其中请假按起步时长补足（见 <see cref="PadToMinimum"/>）。</summary>
    public static Coverage Build(DayTimeline t, IEnumerable<LeaveRequest> leaves, IEnumerable<OutingRequest> outings, IEnumerable<BusinessTripRequest> trips,
        IReadOnlyDictionary<LeaveType, LeaveRule>? leaveRules = null)
    {
        var byRequest = new Dictionary<Guid, IntervalSet>();
        var leave = new List<UtcInterval>(); var outing = new List<UtcInterval>(); var trip = new List<UtcInterval>();

        var leaveSets = leaves.Select(l => (Leave: l, Cover: l.Granularity == RequestGranularity.Hourly
            ? IntervalSet.Of(new UtcInterval(l.StartUtc!.Value, l.EndUtc!.Value))
            : HalfDaySet(t, l.DateFrom, l.DateTo, l.StartPart!.Value, l.EndPart!.Value))).ToList();
        var chains = LeaveChains.Build(t, leaveSets);
        foreach (var (l, set) in leaveSets)
        {
            byRequest[l.Id] = set; leave.AddRange(set);
            var rule = leaveRules?.GetValueOrDefault(l.LeaveType);
            if (rule is { Duration.HalfDayUnit: true })
            {
                // 按上下午申请的本来就是整个半天，不用补
                if (l.Granularity == RequestGranularity.Hourly && !SpansDays(t, l)) leave.AddRange(PadToDayUnit(t, set, rule.Duration));
            }
            else if (rule != null && chains.TryGetValue(l.Id, out var chain) && chain.AnchorId == l.Id && !chain.SpansDays)
                leave.AddRange(PadToMinimum(t, chain.Cover, rule.Duration));
        }
        foreach (var o in outings)
        {
            var set = IntervalSet.Of(new UtcInterval(o.StartUtc, o.EndUtc));
            byRequest[o.Id] = set; outing.AddRange(set);
        }
        foreach (var b in trips)
        {
            var set = HalfDaySet(t, b.DateFrom, b.DateTo, b.StartPart, b.EndPart);
            byRequest[b.Id] = set; trip.AddRange(set);
        }
        return new Coverage(IntervalSet.From(leave), IntervalSet.From(outing), IntervalSet.From(trip), byRequest, chains,
            IntervalSet.From(leaveSets.SelectMany(x => x.Cover)));
    }

    /// <summary>申请跨出当天的核算窗口，即一次申请分到了几天上。起步按「每次申请」，跨天的每天按实际计。</summary>
    public static bool SpansDays(DayTimeline t, DateTime startUtc, DateTime endUtc) => startUtc < t.Window.Start || endUtc > t.Window.End;

    public static bool SpansDays(DayTimeline t, LeaveRequest l)
        => l.Granularity == RequestGranularity.Hourly ? SpansDays(t, l.StartUtc!.Value, l.EndUtc!.Value) : l.DateFrom != l.DateTo;

    /// <summary>请假按起步时长计入的，起步时长内都算请假时段：请 08:00–08:30、起步 1 小时，08:00–09:00 到岗都不算迟到。
    /// 只从请假结束往后沿计入时长的时段补，到班次结束为止，不往前补：下班前请的短假，之前提前走仍记早退（HR 口径）。
    /// 只补起步，不补取整——取整是折算口径，不是请假时段。相连的几张请假按一整串补，只补一次，从整串结束往后补。</summary>
    private static IntervalSet PadToMinimum(DayTimeline t, IntervalSet set, DurationPolicy policy)
    {
        if (set.IsEmpty) return set;
        var basis = RequestDurations.BaseSet(t, policy.DeductLunch);
        var own = Math.Min(set.Intersect(basis).TotalMinutes, t.ScheduledMinutes);
        var missing = own > 0 ? policy.MinimumMinutes - own : 0;
        if (missing <= 0) return set;

        var padded = new List<UtcInterval>(set);
        foreach (var free in basis.Subtract(set).Where(i => i.Start >= set[^1].End))
        {
            var take = Math.Min(missing, free.Minutes);
            padded.Add(new UtcInterval(free.Start, free.Start.AddMinutes(take)));
            if ((missing -= take) == 0) break;
        }
        return IntervalSet.From(padded);
    }

    /// <summary>按天计量的假按起步计入的那部分也算请假时段；同起步一样只从请假结束往后补，至少半天补到那个半天结束，至少一天补到下班。</summary>
    private static IntervalSet PadToDayUnit(DayTimeline t, IntervalSet set, DurationPolicy policy)
    {
        if (set.IsEmpty || RequestDurations.DayUnitTarget(t, policy, set) is not { } target) return set;
        var end = set[^1].End;
        var after = target.Where(i => i.End > end)
            .Select(i => new UtcInterval(i.Start > end ? i.Start : end, i.End));
        return IntervalSet.From(set.Concat(after));
    }

    /// <summary>多日半天申请落到某一天：起始日下午起 → 只覆盖下午；结束日上午止 → 只覆盖上午；其余整天。</summary>
    public static (bool Morning, bool Afternoon) PartsOn(DateOnly date, DateOnly from, DateOnly to, DayPart startPart, DayPart endPart)
    {
        if (date < from || date > to) return (false, false);
        return (!(date == from && startPart == DayPart.Afternoon), !(date == to && endPart == DayPart.Morning));
    }

    private static IntervalSet HalfDaySet(DayTimeline t, DateOnly from, DateOnly to, DayPart startPart, DayPart endPart)
    {
        var (m, a) = PartsOn(t.Date, from, to, startPart, endPart);
        var parts = new List<UtcInterval>();
        if (m) parts.Add(t.Morning);
        if (a) parts.Add(t.Afternoon);
        return IntervalSet.From(parts);
    }
}
