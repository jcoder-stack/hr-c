using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Calculation;

public sealed record PlannedSegment(int Index, UtcInterval Interval);

/// <summary>当日班次落到 UTC 后的时间轴：段、名义时段、半天分界、休息。</summary>
public sealed class DayTimeline
{
    public DateOnly Date { get; }
    public UtcInterval Window { get; }
    public UtcInterval Nominal { get; }
    public IReadOnlyList<PlannedSegment> Segments { get; }
    public DateTime HalfDayBoundaryUtc { get; }
    public UtcInterval? Lunch { get; }
    public DateTime? FlexInEndUtc { get; }
    public bool IsFlexible { get; }
    public bool IsFree { get; }
    public int ScheduledMinutes { get; }
    public IntervalSet SegmentSet { get; }
    /// <summary>当天不计工时的全部休息：午休加班内休息段。</summary>
    public IntervalSet RestSet { get; }
    /// <summary>半天按班次工时对半切，而不是按固定分界时刻；弹性班按到岗收窄后要照同一口径重算分界。</summary>
    private bool HalfDayByWorkMinutes { get; init; }
    public UtcInterval Morning => new(Nominal.Start, HalfDayBoundaryUtc);
    public UtcInterval Afternoon => new(HalfDayBoundaryUtc, Nominal.End);

    private DayTimeline(DateOnly date, UtcInterval window, UtcInterval nominal, IReadOnlyList<PlannedSegment> segments, DateTime boundary, UtcInterval? lunch, DateTime? flexInEnd, bool isFlexible, int scheduledMinutes, bool isFree, IntervalSet rests)
    {
        Date = date; Window = window; Nominal = nominal; Segments = segments; HalfDayBoundaryUtc = boundary; Lunch = lunch; FlexInEndUtc = flexInEnd; IsFlexible = isFlexible; IsFree = isFree; ScheduledMinutes = scheduledMinutes; RestSet = rests;
        SegmentSet = IntervalSet.From(segments.Select(s => s.Interval));
    }

    /// <param name="halfDayByWorkMinutes">半天按当天班次的净工时对半切（上午 = 前一半工时，下午 = 后一半）；
    /// 否则多段班取段间最大空档的中点、其余用 <paramref name="halfDaySplitTime"/>。自由打卡没有班次工时，始终用分界时刻。</param>
    public static DayTimeline? Build(EmployeeDaySchedule schedule, Shift? shift, TimeSpan halfDaySplitTime, TimeZoneInfo tz, int standardWorkdayMinutes, bool halfDayByWorkMinutes = false)
    {
        if (shift == null) return null;
        var date = schedule.Date;
        var window = new UtcInterval(schedule.WindowStartUtc, schedule.WindowEndUtc);
        DateTime At(TimeSpan local) => LocalTime.ToUtc(date, local, tz);

        if (shift.Type == ShiftType.Free)
        {
            // 自由打卡：打卡窗口就是这一天，也是唯一的段（没配窗口时是自然日），申请时长按它计，应出勤按标准工作日分钟计
            var day = window;
            return new DayTimeline(date, window, day, new List<PlannedSegment> { new(0, day) }, SettingBoundary(day, At(halfDaySplitTime)), null, null, false, standardWorkdayMinutes, isFree: true, IntervalSet.Empty);
        }

        if (shift.Type == ShiftType.Fixed)
        {
            var segs = shift.Segments.OrderBy(s => s.Index).Select(s => new PlannedSegment(s.Index, new UtcInterval(At(s.Start), At(s.End)))).ToList();
            var nominal = new UtcInterval(segs[0].Interval.Start, segs[^1].Interval.End);
            UtcInterval? noon = shift.LunchStart.HasValue ? new UtcInterval(At(shift.LunchStart.Value), At(shift.LunchEnd!.Value)) : null;
            var rests = AsSet(noon).Union(IntervalSet.From(shift.RestBreaks.Select(b => new UtcInterval(At(b.Start), At(b.End)))));
            // 休息落在段与段之间时与任何班段都不相交，减出来是零，配了也不会重复扣
            var worked = IntervalSet.From(segs.Select(s => s.Interval)).Subtract(rests);
            var boundary = halfDayByWorkMinutes ? WorkMidpoint(worked) : LargestGapMidpoint(segs) ?? SettingBoundary(nominal, At(halfDaySplitTime));
            return new DayTimeline(date, window, nominal, segs, boundary, noon, null, false, worked.TotalMinutes, isFree: false, rests) { HalfDayByWorkMinutes = halfDayByWorkMinutes };
        }

        var f0 = At(shift.FlexInStart!.Value);
        var f1 = At(shift.LastSegmentEnd);
        var flexNominal = new UtcInterval(f0, f1);
        UtcInterval? lunch = shift.LunchStart.HasValue ? new UtcInterval(At(shift.LunchStart.Value), At(shift.LunchEnd!.Value)) : null;
        // 到岗时刻还不知道，先按最早到岗起算；核算时再由 AnchoredAt 按实际到岗重算
        var flexBoundary = halfDayByWorkMinutes
            ? WorkMidpoint(IntervalSet.Of(new UtcInterval(f0, f0 + (f1 - At(shift.FlexInEnd!.Value)))).Subtract(AsSet(lunch)))
            : SettingBoundary(flexNominal, At(halfDaySplitTime));
        var flexSegments = shift.RequiredPunchCount == 4
            ? new List<PlannedSegment>
            {
                new(0, new UtcInterval(f0, lunch?.Start ?? flexBoundary)),
                new(1, new UtcInterval(lunch?.End ?? flexBoundary, f1))
            }
            : new List<PlannedSegment> { new(0, flexNominal) };
        return new DayTimeline(date, window, flexNominal, flexSegments, flexBoundary, lunch, At(shift.FlexInEnd!.Value), true, shift.WorkDurationMinutes!.Value, isFree: false, AsSet(lunch)) { HalfDayByWorkMinutes = halfDayByWorkMinutes };
    }

    /// <summary>弹性班按当天到岗时刻收窄成一整天的实际时段：到岗 → 到岗 + 净工时 + 休息。半天与申请时长都按这个时段切，
    /// 否则名义时段里那 1 小时弹性区间会让下午半天一直算到最晚下班。</summary>
    public DayTimeline AnchoredAt(DateTime arrival)
    {
        if (!IsFlexible) return this;
        var start = arrival < Nominal.Start ? Nominal.Start : arrival > FlexInEndUtc!.Value ? FlexInEndUtc.Value : arrival;
        var nominal = new UtcInterval(start, start + (Nominal.End - FlexInEndUtc.Value));
        var segments = Segments.Count == 1
            ? new List<PlannedSegment> { new(0, nominal) }
            : new List<PlannedSegment> { new(0, new UtcInterval(start, Segments[0].Interval.End)), new(1, new UtcInterval(Segments[1].Interval.Start, nominal.End)) };
        var boundary = HalfDayByWorkMinutes ? WorkMidpoint(IntervalSet.Of(nominal).Subtract(RestSet))
            : HalfDayBoundaryUtc > nominal.Start && HalfDayBoundaryUtc < nominal.End ? HalfDayBoundaryUtc : nominal.Start + (nominal.End - nominal.Start) / 2;
        return new DayTimeline(Date, Window, nominal, segments, boundary, Lunch, FlexInEndUtc, true, ScheduledMinutes, isFree: false, RestSet) { HalfDayByWorkMinutes = HalfDayByWorkMinutes };
    }

    private static IntervalSet AsSet(UtcInterval? interval) => interval.HasValue ? IntervalSet.Of(interval.Value) : IntervalSet.Empty;

    /// <summary>净工时过半的那个时刻：之前是上午半天，之后是下午半天。恰好落在休息前沿时取休息开始，休息归下午，反正不计时长。</summary>
    private static DateTime WorkMidpoint(IntervalSet worked)
    {
        var remaining = worked.TotalMinutes / 2.0;
        foreach (var interval in worked)
        {
            if (remaining <= interval.Minutes) return interval.Start.AddMinutes(remaining);
            remaining -= interval.Minutes;
        }
        return worked[^1].End;
    }

    private static DateTime? LargestGapMidpoint(IReadOnlyList<PlannedSegment> segs)
    {
        DateTime? best = null; var bestGap = TimeSpan.Zero;
        for (var i = 1; i < segs.Count; i++)
        {
            var gap = segs[i].Interval.Start - segs[i - 1].Interval.End;
            if (gap > bestGap) { bestGap = gap; best = segs[i - 1].Interval.End + gap / 2; }
        }
        return best;
    }

    private static DateTime SettingBoundary(UtcInterval nominal, DateTime setting)
        => setting > nominal.Start && setting < nominal.End ? setting : nominal.Start + (nominal.End - nominal.Start) / 2;
}
