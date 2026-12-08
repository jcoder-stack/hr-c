using System;
using System.ComponentModel.DataAnnotations;

namespace JcStack.Attendance.Schedule;

/// <summary>把一条标签规则排到 <see cref="BelowRuleId"/> 之上，用于就地化解冲突。</summary>
[Serializable]
public class PrioritiseRuleDto
{
    [Required]
    public Guid BelowRuleId { get; set; }
}
