using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

public sealed record SegmentMatch(int Index, NormalizedPunch? CheckIn, NormalizedPunch? CheckOut)
{
    public IEnumerable<NormalizedPunch> Used
    {
        get
        {
            if (CheckIn != null) yield return CheckIn.Value;
            if (CheckOut != null && CheckOut != CheckIn) yield return CheckOut.Value;
        }
    }
}

internal static class NormalizedPunchEnumerableExtensions
{
    public static NormalizedPunch? FirstOrNull(this IEnumerable<NormalizedPunch> source)
    {
        foreach (var p in source) return p;
        return null;
    }

    public static NormalizedPunch? LastOrNull(this IEnumerable<NormalizedPunch> source)
    {
        NormalizedPunch? last = null;
        foreach (var p in source) last = p;
        return last;
    }
}

public static class FixedShiftMatcher
{
    /// <summary>每段的期望时段：段开始向后、段结束向前各跳过连续的申请覆盖，并钳在段内；整段被覆盖时为零宽（开始 = 结束）。</summary>
    public static IReadOnlyList<UtcInterval> ExpectedSpans(DayTimeline t, Coverage cov)
    {
        var list = new List<UtcInterval>(t.Segments.Count);
        foreach (var seg in t.Segments)
        {
            var start = cov.All.SkipForwardFrom(seg.Interval.Start);
            var end = cov.All.SkipBackwardFrom(seg.Interval.End);
            if (start > seg.Interval.End) start = seg.Interval.End;
            if (end < start) end = start;
            list.Add(new UtcInterval(start, end));
        }
        return list;
    }

    /// <summary>候选打卡以相邻段中点为界归段；段内早于期望时段中点的最早一张为进卡，不早于该中点的最晚一张为出卡（半天假后 12:05 的下班卡因此仍归出卡）。
    /// <paramref name="punchSides"/> 是卡自己记的上下班，只用来定段与段之间空档里的卡归哪一侧。</summary>
    public static IReadOnlyList<SegmentMatch> Match(DayTimeline t, IReadOnlyList<UtcInterval> expectedBySegment, IReadOnlyList<NormalizedPunch> normalPunches,
        IReadOnlyDictionary<Guid, PunchType>? punchSides = null)
    {
        var segs = t.Segments;
        var result = new List<SegmentMatch>(segs.Count);
        var sides = new List<(List<NormalizedPunch> Ins, List<NormalizedPunch> Outs)>(segs.Count);
        for (var i = 0; i < segs.Count; i++)
        {
            var seg = segs[i].Interval;
            var lower = i == 0 ? t.Window.Start : Mid(segs[i - 1].Interval.End, seg.Start);
            var upper = i == segs.Count - 1 ? t.Window.End : Mid(seg.End, segs[i + 1].Interval.Start);
            var expected = expectedBySegment[i];
            var mid = expected.IsEmpty ? Mid(seg.Start, seg.End) : Mid(expected.Start, expected.End);
            var candidates = normalPunches.Where(p => p.PunchTimeUtc >= lower && p.PunchTimeUtc < upper).OrderBy(p => p.PunchTimeUtc).ThenBy(p => p.Id).ToList();
            var checkIn = candidates.Where(p => p.PunchTimeUtc < mid).FirstOrNull();
            var checkOut = candidates.Where(p => p.PunchTimeUtc >= mid).LastOrNull();

            // 首段候选全部晚于中点、末段候选全部早于中点时，两张以上打卡仍可辨认出最早/最晚的一张作为真正的进/出卡；
            // 只有一张打卡时保留缺卡判定（该张已归入另一侧，例如深夜才打的孤卡记为出卡）。仅多段班次适用：
            // 单段班次没有「另一段」可以退化借用，两次进卡就应按缺出卡判旷工，不能借用成一进一出。
            if (checkIn == null && i == 0 && segs.Count > 1 && candidates.Count >= 2)
            {
                checkIn = candidates[0];
                checkOut = candidates[^1];
            }
            else if (checkOut == null && i == segs.Count - 1 && segs.Count > 1 && candidates.Count >= 2)
            {
                checkOut = candidates[^1];
                checkIn = candidates[0];
            }

            result.Add(new SegmentMatch(segs[i].Index, checkIn, checkOut));
            sides.Add((candidates.Where(p => p.PunchTimeUtc < mid).ToList(), candidates.Where(p => p.PunchTimeUtc >= mid).ToList()));
        }
        ReassignAcrossSegmentBoundary(segs, result, sides);
        if (punchSides != null) ReassignGapPunchBySide(segs, result, punchSides);
        return result;
    }

    /// <summary>段与段之间空档里的卡，按位置分不清是前段下班还是后段上班（11:40 下、13:10 上的午休，12:27 那张只因过了中点 12:25 就被算作下午上班卡）。
    /// 卡自己记的方向与挑中的位置相反、而挨着的那一侧正好空着时，让过去：后段挑中的上班卡记的是下班、前段没有下班卡，它是前段下班卡；镜像同理。
    /// 空出来的一侧照常记缺卡。落在班段里的卡不动——位置本身就说明问题，方向反了仍交给班次不符去判。</summary>
    private static void ReassignGapPunchBySide(IReadOnlyList<PlannedSegment> segs, List<SegmentMatch> result, IReadOnlyDictionary<Guid, PunchType> sides)
    {
        for (var i = 0; i + 1 < segs.Count; i++)
        {
            var (prev, next) = (result[i], result[i + 1]);
            var (gapStart, gapEnd) = (segs[i].Interval.End, segs[i + 1].Interval.Start);
            bool InGapAs(NormalizedPunch p, PunchType side)
                => p.PunchTimeUtc >= gapStart && p.PunchTimeUtc <= gapEnd && sides.TryGetValue(p.Id, out var s) && s == side;

            if (prev.CheckOut == null && next.CheckIn is { } p && p != next.CheckOut && InGapAs(p, PunchType.CheckOut))
            {
                result[i] = prev with { CheckOut = p };
                result[i + 1] = next with { CheckIn = null };
            }
            else if (next.CheckIn == null && prev.CheckOut is { } q && q != prev.CheckIn && InGapAs(q, PunchType.CheckIn))
            {
                result[i] = prev with { CheckOut = null };
                result[i + 1] = next with { CheckIn = q };
            }
        }
    }

    /// <summary>相邻两段以中点分界会把提前到岗的下一段进卡算进上一段的出卡侧（四段夜班 02:00 下班、04:00 上班，02:40 那张归到了前段），
    /// 下一段因此缺进卡而前段却多出一张没用上的卡。哪一侧多出来一张、另一侧正好缺一张时，把多出的那张让过去：
    /// 前段出卡侧多于一张且后段没有进卡，最晚的一张是后段进卡；后段进卡侧多于一张且前段没有出卡，最早的一张是前段出卡。
    /// 已被本段另一侧用掉的卡不算多出来的：首段/末段退化取一进一出时，出卡侧里的进卡（或进卡侧里的出卡）不能再让出去。</summary>
    private static void ReassignAcrossSegmentBoundary(IReadOnlyList<PlannedSegment> segs, List<SegmentMatch> result, List<(List<NormalizedPunch> Ins, List<NormalizedPunch> Outs)> sides)
    {
        for (var i = 0; i + 1 < segs.Count; i++)
        {
            var (prev, next) = (result[i], result[i + 1]);
            var prevOuts = sides[i].Outs.Where(p => p != prev.CheckIn).ToList();
            var nextIns = sides[i + 1].Ins.Where(p => p != next.CheckOut).ToList();
            if (next.CheckIn == null && prevOuts.Count >= 2)
            {
                result[i] = prev with { CheckOut = prevOuts[0] };
                result[i + 1] = next with { CheckIn = prevOuts[^1] };
            }
            else if (prev.CheckOut == null && nextIns.Count >= 2)
            {
                result[i] = prev with { CheckOut = nextIns[0] };
                result[i + 1] = next with { CheckIn = nextIns[^1] };
            }
        }
    }

    internal static DateTime Mid(DateTime a, DateTime b) => a + (b - a) / 2;
}
