using System;
using JcStack.Attendance.Calculation;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class GetAdjustedRequestsInput : PagedResultRequestDto
{
    public Guid? DepartmentId { get; set; }
    public bool IncludeSubDepartments { get; set; } = true;
    /// <summary>关键字，匹配员工姓名、工号或企微账号；与部门筛选取交集。</summary>
    public string? Filter { get; set; }
    /// <summary>只看折算或只看时刻零碎；不传为全部。</summary>
    public AdjustedRequestCategory? Category { get; set; }
}
