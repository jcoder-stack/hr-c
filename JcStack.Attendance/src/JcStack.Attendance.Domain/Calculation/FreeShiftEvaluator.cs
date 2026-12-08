using System.Collections.Generic;

namespace JcStack.Attendance.Calculation;

public static class FreeShiftEvaluator
{
    /// <summary>自由打卡：首卡为进、末卡为出，工时 = 两卡之差扣掉仅请假覆盖；不判迟到、早退、旷工；全天假勤不判缺卡。</summary>
    public static (SegmentOutcome Segment, SegmentMatch Match) Evaluate(DayTimeline t, IReadOnlyList<NormalizedPunch> normal, Coverage cov)
    {
        var seg = t.Segments[0];
        NormalizedPunch? first = normal.Count > 0 ? normal[0] : null;
        NormalizedPunch? last = normal.Count > 1 ? normal[^1] : null;
        var match = new SegmentMatch(0, first, last);
        // 自由打卡没有时段可比对，只有全天假勤（上午、下午都有覆盖）才不追缺卡；半天假勤只打一张卡仍是缺卡
        var excused = cov.All.Intersect(t.Morning).TotalMinutes > 0 && cov.All.Intersect(t.Afternoon).TotalMinutes > 0;
        var flags = AttendanceIssueFlags.None;
        if (first == null && !excused) flags |= AttendanceIssueFlags.MissingCheckIn;
        if (last == null && !excused) flags |= AttendanceIssueFlags.MissingCheckOut;
        var work = first != null && last != null
            ? IntervalSet.Of(new UtcInterval(first.Value.PunchTimeUtc, last.Value.PunchTimeUtc)).Intersect(seg.Interval).Subtract(cov.LeaveTime).TotalMinutes
            : 0;
        var outcome = new SegmentOutcome(0, seg.Interval.Start, seg.Interval.End, seg.Interval.Start, seg.Interval.End,
            first?.PunchTimeUtc, last?.PunchTimeUtc, work, 0, 0, 0, 0, 0, flags);
        return (outcome, match);
    }
}
