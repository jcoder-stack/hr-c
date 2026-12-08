using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Calculation;

public static class FlexibleExpectations
{
    /// <summary>当天按哪个时刻算到岗：进卡与假勤开始取早的那个，钳制到弹性区间。没有进卡时，假勤从弹性区间内开始就视同那时到岗；
    /// 从区间之后才开始的假勤不能充当到岗，仍按区间起点算。</summary>
    public static DateTime Arrival(DayTimeline t, Coverage cov, IReadOnlyList<SegmentMatch> matches)
    {
        var f0 = t.Nominal.Start; var flexEnd = t.FlexInEndUtc!.Value;
        DateTime? coverageStart = null;
        foreach (var i in cov.All.Intersect(t.Nominal)) { coverageStart = i.Start; break; }
        var checkIn = matches[0].CheckIn?.PunchTimeUtc;
        DateTime? candidate = checkIn is { } p ? (coverageStart is { } c && c < p ? c : p) : coverageStart is { } s && s <= flexEnd ? s : null;
        if (candidate is not { } at) return f0;
        return at < f0 ? f0 : at > flexEnd ? flexEnd : at;
    }

    /// <summary>
    /// 晚到晚走：期望上班 = 进卡钳制到弹性区间后跳过连续的请假/出差覆盖；期望下班 = 从期望上班往后，跳过午休与请假/出差，累计满（净工时 − 请假/出差覆盖的工作分钟）的时刻。
    /// 请假/出差从某时刻起一直覆盖到名义结束时，期望下班不早于该时刻（假从那时开始，之前照常在岗）。
    /// </summary>
    public static (DateTime Start, DateTime End) Compute(DayTimeline t, Coverage cov, IReadOnlyList<SegmentMatch> matches)
    {
        var f0 = t.Nominal.Start; var f1 = t.Nominal.End; var flexEnd = t.FlexInEndUtc!.Value;
        var rawIn = matches[0].CheckIn?.PunchTimeUtc ?? f0;
        var start = rawIn < f0 ? f0 : rawIn > flexEnd ? flexEnd : rawIn;
        // 请假覆盖与休息会交替：跳过上午的假落到休息开头，跳过休息又可能落进下午的假，反复推到不再前进为止
        for (var i = 0; i < 4; i++)
        {
            var before = start;
            start = cov.LeaveAndTrip.SkipForwardFrom(start);
            if (t.Lunch is { } rest && start >= rest.Start && start < rest.End) start = rest.End;
            if (start == before) break;
        }
        if (start > f1) start = f1;

        var coveredWork = cov.LeaveAndTrip.Intersect(t.Nominal).Subtract(t.RestSet).TotalMinutes;
        var remaining = Math.Max(0, t.ScheduledMinutes - coveredWork);
        // 请假夹在当天中间时，那段时间既不是工时也不能拿来补工时，要跳过去往后累计，否则应下班会提前一整段假
        var end = WalkForward(start, remaining, cov.LeaveAndTrip.Union(t.RestSet), f1);

        var trailing = cov.LeaveAndTrip.SkipBackwardFrom(f1);
        if (trailing < f1 && trailing > end) end = trailing;
        if (end > f1) end = f1;
        if (end < start) end = start;
        return (start, end);
    }

    private static DateTime WalkForward(DateTime from, int minutes, IntervalSet busy, DateTime limit)
    {
        if (minutes <= 0 || from >= limit) return from;
        var left = minutes;
        foreach (var free in IntervalSet.Of(new UtcInterval(from, limit)).Subtract(busy))
        {
            if (free.Minutes >= left) return free.Start.AddMinutes(left);
            left -= free.Minutes;
        }
        return limit;
    }
}
