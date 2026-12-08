using System;

namespace JcStack.Attendance.Settlement;

/// <summary>四张 HR 版式表导出用的迟到早退累计折事假规则，两档阶梯：当月迟到分钟与早退分钟之和超过第一档门槛折 <see cref="Days"/> 天，
/// 超过第二档门槛改折 <see cref="SecondDays"/> 天。门槛与天数都由租户设置给出，第一档任一为空即没有这条规则，第二档为空即只有一档。</summary>
public sealed record LateEarlyPenalty(int ThresholdMinutes, decimal Days, int? SecondThresholdMinutes, decimal? SecondDays)
{
    /// <summary>第二档只在门槛与天数都填了才生效；两项是否成对、是否高于第一档由设置的更新入口把关。</summary>
    public static LateEarlyPenalty? From(int? thresholdMinutes, decimal? days, int? secondThresholdMinutes, decimal? secondDays)
    {
        if (thresholdMinutes is not > 0 || days is not > 0m)
            return null;
        var second = secondThresholdMinutes is > 0 && secondDays is > 0m;
        return new LateEarlyPenalty(thresholdMinutes.Value, days.Value,
            second ? secondThresholdMinutes : null, second ? secondDays : null);
    }

    /// <summary>按分钟落在哪一档折的天数，没超过第一档门槛为 0；不受出勤天数限制，由各表按自己的出勤列封顶。</summary>
    public decimal DaysFor(int lateMinutes, int earlyLeaveMinutes)
    {
        var minutes = (long)lateMinutes + earlyLeaveMinutes;
        if (minutes <= ThresholdMinutes)
            return 0m;
        return SecondThresholdMinutes is { } second && SecondDays is { } secondDays && minutes > second ? secondDays : Days;
    }

    /// <summary>实际折掉的天数：折的天数不超过实际出勤天数。</summary>
    public decimal DaysFor(int lateMinutes, int earlyLeaveMinutes, decimal actualWorkDays)
        => Math.Min(DaysFor(lateMinutes, earlyLeaveMinutes), Math.Max(actualWorkDays, 0m));
}
