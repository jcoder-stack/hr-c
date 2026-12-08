using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Directory;

[Serializable]
public class EmployeeDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public string? EmployeeNo { get; set; }
    public string Name { get; set; } = null!;
    public string? DepartmentName { get; set; }
    public string? Title { get; set; }
    public DateOnly? HireDate { get; set; }
    public DateOnly? LeaveDate { get; set; }
    public EmployeeStatus Status { get; set; }
    /// <summary>离职日期按企微打卡接口查不到账号（301023）推断，记发现当天，待花名册或 HR 确认。</summary>
    public bool IsLeaveInferred { get; set; }
    /// <summary>全部任职区间，按时间先后；HireDate / LeaveDate 是最后一段。</summary>
    public List<EmploymentSpanDto> Employments { get; set; } = new();
    public List<EmployeeExternalIdDto> ExternalIds { get; set; } = new();
    public string? ExternalGroupName { get; set; }
    public string? ExternalShiftText { get; set; }
    public string? ArchiveNo { get; set; }
    public string? Gender { get; set; }
    public string? Grade { get; set; }
    public string? Factory { get; set; }
    public string? RosterGroupName { get; set; }
    /// <summary>计薪方式，花名册导入与人工调整以最后一次写入为准；未标记为空。</summary>
    public PayType? PayType { get; set; }
    /// <summary>劳动关系主体，只由花名册导入写入。</summary>
    public string? LaborEntity { get; set; }

    /// <summary>员工归属的全部部门，企微导出顺序。</summary>
    public List<EmployeeDepartmentDto> Departments { get; set; } = new();
}
