using System;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Timing;

namespace JcStack.Attendance.Settlement;

public static class RequestAdjustmentDtoMapper
{
    public static RequestAdjustmentDto? ToDto(RequestAdjustmentResult? r)
        => r == null ? null : new RequestAdjustmentDto { Reasons = r.Reasons.ToList(), MinimumMinutes = r.MinimumMinutes, RoundingMinutes = r.RoundingMinutes, RoundingMode = r.RoundingMode, ChainMinutes = r.ChainMinutes, MinimumHalfDays = r.MinimumHalfDays, OutsideShiftMinutes = r.OutsideShiftMinutes };

    /// <summary>原因含时刻零碎时，另给这张单在这一天的起止（租户时区）；周期视图与被折算列表经由这里得到同一组值。</summary>
    public static RequestAdjustmentDto? ToDto(RequestAdjustmentResult? r, UtcInterval? dayCover, TimeZoneInfo tz)
    {
        var dto = ToDto(r);
        if (dto == null || !dto.Reasons.Contains(RequestAdjustmentReason.FragmentedTime) || dayCover is not { IsEmpty: false } c) return dto;
        dto.StartLocal = LocalTime.ToLocal(c.Start, tz).ToString("HH:mm");
        dto.EndLocal = LocalTime.ToLocal(c.End, tz).ToString("HH:mm");
        return dto;
    }
}
