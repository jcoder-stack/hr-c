using System;

namespace JcStack.Attendance.Policy;

/// <summary>考勤组或班次的一版规则；生效到下一版生效日的前一天。</summary>
[Serializable]
public class PolicyVersionDto
{
    /// <summary>为空表示从一开始就用这一版。</summary>
    public DateOnly? EffectiveFrom { get; set; }
    public string Name { get; set; } = null!;
}
