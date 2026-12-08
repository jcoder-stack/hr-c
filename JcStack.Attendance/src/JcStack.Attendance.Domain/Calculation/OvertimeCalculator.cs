using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Calculation;

/// <param name="Spans">计入加班的在岗时段。</param>
/// <param name="InShiftMinutes">其中落在班段内、要从正班扣掉的分钟（取整前）；非工作日没有正班，为 0。</param>
public readonly record struct OvertimeOutcome(IntervalSet Spans, int InShiftMinutes)
{
    /// <summary>取整前的加班分钟。</summary>
    public int Minutes => Spans.TotalMinutes;
}

/// <summary>按班次加班起算时刻统计当天加班。在岗时段沿用核算的进出卡配对，不另起一套；休息时间不算。</summary>
internal static class OvertimeCalculator
{
    /// <summary>工作日加班 = 在岗 ∩ [起算时刻, +∞)，其中落在班段内的部分同时记为 <see cref="OvertimeOutcome.InShiftMinutes"/>：正班 + 加班 = 实际在岗，不重叠。
    /// 非工作日（<paramref name="restDay"/>）没有正班，模板各段内的在岗与起算以后的在岗都算加班，二者不重复计。</summary>
    public static OvertimeOutcome Measure(DayTimeline timeline, IntervalSet present, DateTime startUtc, bool restDay)
    {
        var worked = present.Subtract(timeline.RestSet);
        var afterStart = worked.Intersect(new UtcInterval(startUtc, DateTime.MaxValue));
        var inShift = worked.Intersect(timeline.SegmentSet);
        return restDay
            ? new OvertimeOutcome(afterStart.Union(inShift), 0)
            : new OvertimeOutcome(afterStart, afterStart.Intersect(timeline.SegmentSet).TotalMinutes);
    }

    /// <summary>工作日在岗时段：两端都有卡的段取进卡到出卡；末段出卡后还有一张被当作加班打卡的补卡时，算到那张补卡。
    /// <paramref name="fillMissing"/>：这一段缺的卡要不要按段边界补齐，与正班工时同一个口径。</summary>
    public static IntervalSet WorkdayPresence(IReadOnlyList<SegmentOutcome> segments, DateTime? extendedCheckOutUtc, Func<SegmentOutcome, bool>? fillMissing = null)
    {
        var lastIndex = segments.Max(s => s.Index);
        return IntervalSet.From(segments
            .Where(s => (s.CheckInUtc != null && s.CheckOutUtc != null) || fillMissing?.Invoke(s) == true)
            .Select(s => (s.Index, In: s.CheckInUtc ?? s.PlannedStartUtc, Out: s.CheckOutUtc ?? s.PlannedEndUtc))
            .Select(s => (s.In, Out: s.Index == lastIndex && extendedCheckOutUtc > s.Out ? extendedCheckOutUtc.Value : s.Out))
            .Where(s => s.In < s.Out)
            .Select(s => new UtcInterval(s.In, s.Out)));
    }

    /// <summary>非工作日在岗时段：按模板各段挑出的进出卡依次串起来，一张进卡接到其后最近的出卡，可以跨段——
    /// 休息日来加班的人常常只打来去两张卡，不会按模板在段间补打。接不上出卡的进卡、前面没有进卡的出卡都不算。</summary>
    public static IntervalSet RestDayPresence(IReadOnlyList<SegmentMatch> matches)
    {
        var spans = new List<UtcInterval>();
        DateTime? openedAt = null;
        foreach (var m in matches.OrderBy(m => m.Index))
        {
            if (m.CheckIn is { } i) openedAt = i.PunchTimeUtc;
            if (m.CheckOut is { } o && openedAt is { } start)
            {
                spans.Add(new UtcInterval(start, o.PunchTimeUtc));
                openedAt = null;
            }
        }
        return IntervalSet.From(spans);
    }

    /// <summary>非工作日被挑进班段、却没成为任何一段在岗端点的卡数：只有上班卡没有后续下班卡，或只有下班卡而前面没有开着的上班卡。</summary>
    public static int RestDayUnpaired(IReadOnlyList<SegmentMatch> matches)
    {
        var unpaired = 0;
        var open = false;
        foreach (var m in matches.OrderBy(m => m.Index))
        {
            if (m.CheckIn != null)
            {
                if (open) unpaired++;
                open = true;
            }
            if (m.CheckOut != null)
            {
                if (open) open = false;
                else unpaired++;
            }
        }
        return open ? unpaired + 1 : unpaired;
    }

    /// <summary>当天总数不足 <see cref="OvertimeRule.MinimumMinutes"/>（起步）记 0；达到的按 <see cref="OvertimeRule.RoundingMode"/> 取整到 <see cref="OvertimeRule.RoundingMinutes"/>（0 = 按实际分钟，方式不起作用；四舍五入时正好一半进位；向下取整配了 <see cref="OvertimeRule.RoundingToleranceMinutes"/> 时离下一档差得不多就进位），再按 <see cref="OvertimeRule.DailyCapMinutes"/> 封顶；不逐段取整。</summary>
    public static int Round(int minutes, OvertimeRule rule)
    {
        if (rule.MinimumMinutes is { } minimum && minutes < minimum) return 0;
        var rounded = rule.RoundingMinutes > 0 && rule.RoundingMode is { } mode
            ? RoundToStep(minutes, rule.RoundingMinutes, mode, rule.RoundingToleranceMinutes ?? 0)
            : minutes;
        return rule.DailyCapMinutes is { } cap ? Math.Min(rounded, cap) : rounded;
    }

    /// <summary><paramref name="set"/> 末尾合计 <paramref name="minutes"/> 分钟的那一截；不够时取全部。</summary>
    public static IntervalSet LastMinutes(IntervalSet set, int minutes)
    {
        var taken = new List<UtcInterval>();
        for (var i = set.Count - 1; i >= 0 && minutes > 0; i--)
        {
            var x = set[i];
            var take = Math.Min(minutes, x.Minutes);
            taken.Add(new UtcInterval(x.End.AddMinutes(-take), x.End));
            minutes -= take;
        }
        return IntervalSet.From(taken);
    }

    /// <summary>按 <paramref name="rule"/> 取整后的当天加班，连同时段、规则与起算时刻一起留作解释。自由打卡没有起算时刻，<paramref name="startTime"/> 为空。</summary>
    public static (int Minutes, OvertimeDetail Detail) Settle(OvertimeOutcome outcome, OvertimeRule rule, TimeSpan? startTime)
        => (Round(outcome.Minutes, rule),
            new OvertimeDetail(outcome.Spans.ToList(), outcome.Minutes, rule.RoundingMinutes, rule.RoundingMode, rule.DailyCapMinutes, StartTime: startTime, MinimumMinutes: rule.MinimumMinutes, RoundingToleranceMinutes: rule.RoundingToleranceMinutes));

    private static int RoundToStep(int minutes, int step, RoundingMode mode, int tolerance) => mode switch
    {
        RoundingMode.Up => (minutes + step - 1) / step * step,
        RoundingMode.Nearest => (minutes + step / 2) / step * step,
        _ => (minutes + tolerance) / step * step
    };

    public static DayKindCategory CategoryOf(DayKind kind) => kind switch
    {
        DayKind.ScheduledWorkday => DayKindCategory.Workday,
        DayKind.PublicHoliday => DayKindCategory.PublicHoliday,
        _ => DayKindCategory.RestDay
    };
}
