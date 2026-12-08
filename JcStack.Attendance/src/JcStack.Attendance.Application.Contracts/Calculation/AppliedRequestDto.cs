using System;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

[Serializable]
public class AppliedRequestDto
{
    public AppliedRequestKind Kind { get; set; }
    public Guid RequestId { get; set; }
    public LeaveType? LeaveType { get; set; }
    public int RawMinutes { get; set; }
    public int EffectiveMinutes { get; set; }
    /// <summary>几张相连请假中起步的那张给出整串在班内的分钟。</summary>
    public int? ChainMinutes { get; set; }
    /// <summary>请假的开始或结束时刻零碎，按实际分钟计入。</summary>
    public bool FragmentedTime { get; set; }
    /// <summary>HR 确认以企微统计时长为准，按企微时长计入。</summary>
    public bool StatedPreferred { get; set; }
    /// <summary>以企微为准时系统本来算的分钟。</summary>
    public int? SystemMinutes { get; set; }
    /// <summary>口径开了「班外照单据计入」时，含在时长里的上班前、下班后分钟。</summary>
    public int OutsideShiftMinutes { get; set; }
}
