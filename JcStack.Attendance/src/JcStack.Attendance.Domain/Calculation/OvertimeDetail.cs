using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Calculation;

/// <summary>当天加班怎么来的：计入加班的在岗时段、取整前的分钟与核算时套用的取整规则。只供解释，加班数以 <see cref="DayFigures.OvertimeMinutes"/> 为准。</summary>
/// <param name="Spans">计入加班的在岗时段（UTC，已扣休息时间）。</param>
/// <param name="MeasuredMinutes">各时段合计、取整前的分钟。</param>
/// <param name="RoundingMinutes">取整步长，0 = 按实际分钟。</param>
/// <param name="DailyCapMinutes">每日封顶，空 = 不封顶。</param>
/// <param name="WholeDay">这个工作日的在岗工时整天记了加班（正班为 0）。</param>
/// <param name="MinimumMinutes">起步分钟，不足记 0；空 = 不设起步。</param>
/// <param name="RoundingToleranceMinutes">取整容忍：向下取整时离下一档差这么多分钟以内算满；空 = 不容忍。</param>
/// <param name="UnpairedPunches">非工作日套班次配对后没配成对的卡数（如午后回来漏打上班卡，只剩一张下班卡）：这些卡前后的在岗没算进加班，加班可能少算。</param>
/// <param name="StartTime">核算时套用的班次加班起算时刻（租户本地）；空 = 这条明细早于记录起算时刻，重算后补上。</param>
public sealed record OvertimeDetail(IReadOnlyList<UtcInterval> Spans, int MeasuredMinutes, int RoundingMinutes, RoundingMode? RoundingMode, int? DailyCapMinutes, bool WholeDay = false, TimeSpan? StartTime = null, int? MinimumMinutes = null, int UnpairedPunches = 0, int? RoundingToleranceMinutes = null)
{
    public bool Equals(OvertimeDetail? other)
        => other != null && Spans.SequenceEqual(other.Spans) && MeasuredMinutes == other.MeasuredMinutes && RoundingMinutes == other.RoundingMinutes
           && RoundingMode == other.RoundingMode && DailyCapMinutes == other.DailyCapMinutes && WholeDay == other.WholeDay && StartTime == other.StartTime && MinimumMinutes == other.MinimumMinutes && UnpairedPunches == other.UnpairedPunches && RoundingToleranceMinutes == other.RoundingToleranceMinutes;

    public override int GetHashCode()
        => HashCode.Combine(Spans.Aggregate(0, (h, s) => HashCode.Combine(h, s)), MeasuredMinutes, RoundingMinutes, RoundingMode, DailyCapMinutes, WholeDay, StartTime, HashCode.Combine(MinimumMinutes, UnpairedPunches, RoundingToleranceMinutes));
}
