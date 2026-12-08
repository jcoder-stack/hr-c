using System;
using System.ComponentModel.DataAnnotations;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Policy;

[Serializable]
public class CreateUpdateRequestPolicyDto : ExtensibleObject
{
    [Required] public RequestKind Kind { get; set; }
    /// <summary>仅请假填写，外出与出差必须为空。</summary>
    public LeaveType? LeaveType { get; set; }
    public LeaveDurationBasis DurationBasis { get; set; } = LeaveDurationBasis.ScheduledWorkdays;
    [Range(0, 1440)] public int MinimumMinutes { get; set; }
    [Range(0, 1440)] public int RoundingMinutes { get; set; }
    [EnumDataType(typeof(RoundingMode))] public RoundingMode RoundingMode { get; set; }
    public bool DeductLunch { get; set; }
    /// <summary>按天：至少半天、不满半天按半天，起步与取整不再生效。仅请假。</summary>
    [EnumDataType(typeof(DurationUnit))] public DurationUnit Unit { get; set; }
    /// <summary>按天时的起步，半天数：0 不起步、1 为 0.5 天、2 为 1 天；按小时时必须为 0。</summary>
    [Range(0, 2)] public int MinimumHalfDays { get; set; }
    /// <summary>落在一天内的请假，单据在上班前、下班后的部分照单据计入；只有请假可开。</summary>
    public bool CountOutsideShift { get; set; }
}
