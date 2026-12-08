using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class AssignmentRuleDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public Guid AttendanceGroupId { get; set; }
    public Guid? DepartmentId { get; set; }
    public Guid? TagId { get; set; }
    public string? TagName { get; set; }
    public int Priority { get; set; }
    public bool IsTagTarget { get; set; }
    public bool IncludeSubDepartments { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public List<Guid> ExcludedEmployeeIds { get; set; } = new();

    /// <summary>本次保存顺带做的对账结果；只在保存接口返回，查询与列表为 null。</summary>
    public ExpansionOutcomeDto? LastExpansion { get; set; }
}
