using System;

namespace JcStack.Attendance.Policy;

/// <summary>改一条登记：只能改对应的组与日期，名字是这条登记的身份，换名字请删了重登。</summary>
[Serializable]
public class UpdateRuleGroupMappingDto
{
    /// <summary>为空表示登记为「忽略」。</summary>
    public Guid? AttendanceGroupId { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    /// <summary>为空表示一直有效。</summary>
    public DateOnly? EffectiveTo { get; set; }
}
