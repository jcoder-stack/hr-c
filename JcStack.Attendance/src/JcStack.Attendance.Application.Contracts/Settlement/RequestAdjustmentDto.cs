using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Settlement;

/// <summary>申请口径折算了某张申请当天时长的原因与当时生效的口径数值；只填原因用到的那几个。</summary>
[Serializable]
public class RequestAdjustmentDto
{
    public List<RequestAdjustmentReason> Reasons { get; set; } = new();
    public int? MinimumMinutes { get; set; }
    public int? RoundingMinutes { get; set; }
    public RoundingMode? RoundingMode { get; set; }
    /// <summary>合算起步时整串相连请假在班内的分钟。</summary>
    public int? ChainMinutes { get; set; }
    /// <summary>按天计的起步，半天数：1 为 0.5 天、2 为 1 天。</summary>
    public int? MinimumHalfDays { get; set; }
    /// <summary>原因含班外照单据计入时，计入的上班前、下班后分钟。</summary>
    public int? OutsideShiftMinutes { get; set; }
    /// <summary>原因含时刻零碎时，这张单在这一天的起止（租户时区，HH:mm）。</summary>
    public string? StartLocal { get; set; }
    public string? EndLocal { get; set; }
}
