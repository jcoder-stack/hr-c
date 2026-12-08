using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>某考勤组当天适用的起算时刻、凌晨截止时刻、最晚卡门槛与午休起止（相对当日 00:00）。</summary>
public sealed record MachineRule(TimeSpan StartTime, TimeSpan NightCutoff, TimeSpan? MinLastPunch = null, TimeSpan? LunchStart = null, TimeSpan? LunchEnd = null);

public sealed record MachineDayContext(bool Scheduled, bool IsWorkday, Guid? GroupId, MachineRule? Rule, bool Employed);

public sealed record MachineDay(
    DateOnly Date,
    IReadOnlyList<DateTime> Punches,
    bool IsWorkday,
    Guid? GroupId,
    DateTime? RuleStartTime,
    DateTime? Start,
    DateTime? End,
    int Minutes,
    OvertimeMachineIssue Issue,
    MachineRule? Rule = null,
    int LunchMinutes = 0)
{
    /// <summary>有效时长1：末卡没过最晚卡门槛的工作日记 0；没有配门槛时就是实际分钟。门槛只管工作日。</summary>
    public int ThresholdMinutes
        => IsWorkday && Rule?.MinLastPunch is { } threshold && Punches[^1] < Date.ToDateTime(TimeOnly.MinValue) + threshold ? 0 : Minutes;
}

/// <summary>由加班机刷卡算出每天的加班分钟；不取整、不设门槛与封顶。</summary>
public static class OvertimeMachineCalculator
{
    public static IReadOnlyList<MachineDay> Calculate(
        IEnumerable<(DateOnly Date, int MinuteOfDay)> cards,
        Func<DateOnly, MachineDayContext> contextOf)
    {
        var cache = new Dictionary<DateOnly, MachineDayContext>();
        MachineDayContext Ctx(DateOnly d)
        {
            if (!cache.TryGetValue(d, out var c))
            {
                c = contextOf(d);
                cache[d] = c;
            }
            return c;
        }

        var byDay = cards
            .Select(c => c.Date.ToDateTime(TimeOnly.MinValue).AddMinutes(c.MinuteOfDay))
            .Distinct()
            .GroupBy(t => Attribute(t, Ctx))
            .OrderBy(g => g.Key);

        return byDay.Select(g => Evaluate(g.Key, g.OrderBy(t => t).ToList(), Ctx(g.Key))).ToList();
    }

    /// <summary>凌晨的卡属于前一天的加班，但前一天必须在职、有排班与规则，且卡严格早于截止时刻。</summary>
    private static DateOnly Attribute(DateTime time, Func<DateOnly, MachineDayContext> ctx)
    {
        var day = DateOnly.FromDateTime(time);
        var previous = ctx(day.AddDays(-1));
        if (previous.Employed && previous.Scheduled && previous.GroupId != null
            && previous.Rule != null && time.TimeOfDay < previous.Rule.NightCutoff)
            return day.AddDays(-1);
        return day;
    }

    private static MachineDay Evaluate(DateOnly date, IReadOnlyList<DateTime> punches, MachineDayContext ctx)
    {
        MachineDay Skip(OvertimeMachineIssue issue) =>
            new(date, punches, ctx.IsWorkday, ctx.GroupId, null, null, null, 0, issue, ctx.Rule);

        if (!ctx.Employed) return Skip(OvertimeMachineIssue.NotEmployed);
        if (!ctx.Scheduled || ctx.GroupId == null) return Skip(OvertimeMachineIssue.NoSchedule);
        if (ctx.Rule == null) return Skip(OvertimeMachineIssue.NoRule);

        if (ctx.IsWorkday)
        {
            var start = date.ToDateTime(TimeOnly.MinValue) + ctx.Rule.StartTime;
            var last = punches[^1];
            var minutes = (int)(last - start).TotalMinutes;
            return minutes > 0
                ? new MachineDay(date, punches, true, ctx.GroupId, start, start, last, minutes, OvertimeMachineIssue.None, ctx.Rule)
                : Skip(OvertimeMachineIssue.OnlyBeforeStart) with { RuleStartTime = start };
        }

        if (punches.Count < 2) return Skip(OvertimeMachineIssue.SinglePunchOnRestDay);
        var first = punches[0];
        var end = punches[^1];
        var lunch = LunchBetween(date, first, end, ctx.Rule);
        return new MachineDay(date, punches, false, ctx.GroupId, null, first, end, (int)(end - first).TotalMinutes - lunch, OvertimeMachineIssue.None, ctx.Rule, lunch);
    }

    /// <summary>起止完整盖住午休才扣整段；只碰到一部分的不扣，没配午休的不扣。</summary>
    private static int LunchBetween(DateOnly date, DateTime first, DateTime last, MachineRule rule)
    {
        if (rule is not { LunchStart: { } from, LunchEnd: { } to }) return 0;
        var midnight = date.ToDateTime(TimeOnly.MinValue);
        return first <= midnight + from && last >= midnight + to ? (int)(to - from).TotalMinutes : 0;
    }
}
