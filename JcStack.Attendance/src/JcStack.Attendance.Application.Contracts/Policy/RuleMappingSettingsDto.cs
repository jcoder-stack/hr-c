using System;

namespace JcStack.Attendance.Policy;

/// <summary>规则对应页的设置。</summary>
[Serializable]
public class RuleMappingSettingsDto
{
    /// <summary>企微规则从这天起决定考勤组，之前只按花名册等其他来源；为空即不限制。</summary>
    public DateOnly? WeComRuleFrom { get; set; }
}
