using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Settlement;

/// <summary>
/// 打卡视图里一天的实际班，与核算同一说法：已核算的工作日直接用核算按时刻挑出的上下班卡，
/// 企微把方向记错的卡（两张都记上班）因此不会显示成配不上对的卡，和当日详情、月报一致。
/// </summary>
public static class CalculatedShiftView
{
    /// <param name="paired">按打卡方向配出的结果，核算说不出时段的天照旧用它。</param>
    /// <param name="segments">核算各段挑中的上下班卡（本地时刻），按段序。</param>
    /// <param name="shiftMismatch">判了班次与打卡不符时核算挑的卡本身就是错的（把早上的下班卡当上班卡），要看实际配对才看得出夜班。</param>
    public static ActualShift Apply(ActualShift paired, IReadOnlyList<(DateTime? In, DateTime? Out)> segments,
        bool workday, bool freeShift, bool shiftMismatch, bool? scheduledCrossesMidnight)
    {
        if (!workday || freeShift || shiftMismatch || segments.Count == 0) return paired;
        if (segments[0].In is not { } start || segments[^1].Out is not { } end) return paired;

        var used = segments.SelectMany(s => new[] { s.In, s.Out }).OfType<DateTime>().ToHashSet();
        var crosses = scheduledCrossesMidnight ?? DateOnly.FromDateTime(end) > DateOnly.FromDateTime(start);
        return new ActualShift(crosses ? ActualShiftLabel.Night : ActualShiftLabel.Day, start, end,
            paired.Unpaired.Where(p => !used.Contains(p.AtLocal)).ToList());
    }
}
