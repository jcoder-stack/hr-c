using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Calculation;

public static class FlexibleShiftMatcher
{
    /// <summary>2 张卡制：首卡进、末卡出，单卡按半天分界判进出；4 张卡制：以午休中点（无午休则分界）把卡分到两段，每段按 2 张卡规则，单卡按该段中点判进出。</summary>
    public static IReadOnlyList<SegmentMatch> Match(DayTimeline t, IReadOnlyList<NormalizedPunch> normalPunches)
    {
        if (t.Segments.Count == 1) return new[] { MatchOne(t.Segments[0], normalPunches, t.HalfDayBoundaryUtc) };

        var split = t.Lunch.HasValue ? FixedShiftMatcher.Mid(t.Lunch.Value.Start, t.Lunch.Value.End) : t.HalfDayBoundaryUtc;
        return new[]
        {
            MatchOne(t.Segments[0], normalPunches.Where(p => p.PunchTimeUtc < split).ToList(), Mid(t.Segments[0])),
            MatchOne(t.Segments[1], normalPunches.Where(p => p.PunchTimeUtc >= split).ToList(), Mid(t.Segments[1]))
        };
    }

    private static SegmentMatch MatchOne(PlannedSegment seg, IReadOnlyList<NormalizedPunch> punches, DateTime singlePunchBoundary)
    {
        var ordered = punches.OrderBy(p => p.PunchTimeUtc).ThenBy(p => p.Id).ToList();
        return ordered.Count switch
        {
            0 => new SegmentMatch(seg.Index, null, null),
            1 => ordered[0].PunchTimeUtc < singlePunchBoundary ? new SegmentMatch(seg.Index, ordered[0], null) : new SegmentMatch(seg.Index, null, ordered[0]),
            _ => new SegmentMatch(seg.Index, ordered[0], ordered[^1])
        };
    }

    private static DateTime Mid(PlannedSegment s) => FixedShiftMatcher.Mid(s.Interval.Start, s.Interval.End);
}
