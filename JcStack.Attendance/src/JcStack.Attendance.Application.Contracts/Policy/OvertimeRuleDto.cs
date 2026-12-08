using System;

namespace JcStack.Attendance.Policy;

[Serializable]
public class OvertimeRuleDto
{
    public DayKindCategory Category { get; set; }
    public OvertimeCompensation Compensation { get; set; }
    public decimal Multiplier { get; set; }
    public int RoundingMinutes { get; set; }
    /// <summary>取整单位大于 0 时必填，不预选。</summary>
    public RoundingMode? RoundingMode { get; set; }
    public int? DailyCapMinutes { get; set; }
    /// <summary>加班起步分钟，不足记 0；空 = 不设起步。</summary>
    public int? MinimumMinutes { get; set; }
    /// <summary>取整容忍分钟：向下取整时离下一档差这么多分钟以内算满；空 = 不容忍。只配合向下取整，须小于取整单位。</summary>
    public int? RoundingToleranceMinutes { get; set; }
}
