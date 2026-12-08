using System;
using System.ComponentModel.DataAnnotations;

namespace JcStack.Attendance.Policy;

[Serializable]
public class CreateRuleGroupMappingDto : UpdateRuleGroupMappingDto
{
    /// <summary>企微规则名或花名册组名；带括号即按完整名称登记，否则按去括号键对应同名的各条规则。</summary>
    [Required, StringLength(AttendanceConsts.MaxExternalGroupNameLength)]
    public string Name { get; set; } = null!;
}
