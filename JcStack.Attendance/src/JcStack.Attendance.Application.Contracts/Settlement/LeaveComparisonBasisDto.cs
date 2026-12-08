using System;
using System.Collections.Generic;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

/// <summary>系统核算这张单的依据：一天内的单给当天班次与单据落在班内的时段，跨天的单给计入与不计的日子。时刻都是租户时区 HH:mm。</summary>
[Serializable]
public class LeaveComparisonBasisDto
{
    /// <summary>当天班次的上班、下班时刻；弹性班已按到岗顺延。</summary>
    public string? ShiftStartLocal { get; set; }
    public string? ShiftEndLocal { get; set; }
    /// <summary>弹性班按到岗顺延过：下班时刻不是排班上写的那个。</summary>
    public bool ShiftShifted { get; set; }
    /// <summary>单据落在班次上下班之间的部分。</summary>
    public string? InShiftStartLocal { get; set; }
    public string? InShiftEndLocal { get; set; }
    /// <summary>单据在上班前、下班后的分钟；默认不计，见 <see cref="OutsideShiftCounted"/>。</summary>
    public int BeforeShiftMinutes { get; set; }
    public int AfterShiftMinutes { get; set; }
    /// <summary>口径开了「班外照单据计入」：上班前、下班后的分钟已计入，不是不计。</summary>
    public bool OutsideShiftCounted { get; set; }
    /// <summary>落在班内的时段里扣掉的分钟：午休、段间休息、被别的申请占掉的部分。</summary>
    public int DeductedMinutes { get; set; }
    /// <summary>扣完之后的班内时长；与系统核算不同时，差额来自申请口径，见 <see cref="Adjustment"/>。</summary>
    public int InShiftMinutes { get; set; }
    public RequestAdjustmentDto? Adjustment { get; set; }

    /// <summary>跨天的单计入了几个排班日。</summary>
    public int CountedDays { get; set; }
    /// <summary>跨天的单在单据日期范围里没有计入的日子与当天类型；没排班的日子 Kind 为空。</summary>
    public List<LeaveComparisonSkippedDayDto> SkippedDays { get; set; } = new();
}

[Serializable]
public class LeaveComparisonSkippedDayDto
{
    public DateOnly Date { get; set; }
    public DayKind? Kind { get; set; }
}
