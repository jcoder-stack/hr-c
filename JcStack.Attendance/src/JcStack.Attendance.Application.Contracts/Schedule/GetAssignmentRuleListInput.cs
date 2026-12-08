using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

/// <summary><see cref="PagedAndSortedResultRequestDto.Sorting"/> 只认 effectiveDate、expiryDate、includeSubDepartments、creationTime（可带 desc），其余值回落到默认序。</summary>
[Serializable]
public class GetAssignmentRuleListInput : PagedAndSortedResultRequestDto
{
    /// <summary>关键字，匹配规则所指部门的名称或编码——规则本身没有名字，人记住的是部门。</summary>
    public string? Filter { get; set; }
}
