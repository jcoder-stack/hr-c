using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Policy;

/// <summary>规则对应表的一行：企微规则名或花名册组名在一段日期内对应哪个考勤组。</summary>
[Serializable]
public class RuleGroupMappingDto : FullAuditedEntityDto<Guid>
{
    /// <summary>登记原文；带括号的是完整名称登记，只对应原名相同的规则。</summary>
    public string Name { get; set; } = null!;
    /// <summary>去括号、去空白后的对应键；不带括号的登记按它对应。</summary>
    public string Key { get; set; } = null!;
    public bool IsExact { get; set; }
    /// <summary>为空表示登记为「忽略」：那几天不按这条规则分配考勤组。</summary>
    public Guid? AttendanceGroupId { get; set; }
    /// <summary>考勤组当前名称；组已删除时为空。</summary>
    public string? AttendanceGroupName { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    /// <summary>为空表示一直有效。</summary>
    public DateOnly? EffectiveTo { get; set; }
    public long? WeComRuleId { get; set; }

    /// <summary>只在保存后返回：重新生成分配后没能自动排上重算的周期。</summary>
    public List<SkippedPeriodDto> RecalculationSkipped { get; set; } = new();
}
