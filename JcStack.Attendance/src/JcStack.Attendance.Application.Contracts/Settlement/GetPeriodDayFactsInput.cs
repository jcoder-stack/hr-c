using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

/// <summary>按人分页：<see cref="PagedResultRequestDto"/> 的翻页单位是员工，不是日行。</summary>
[Serializable]
public class GetPeriodDayFactsInput : PagedResultRequestDto
{
    public Guid? DepartmentId { get; set; }
    public bool IncludeSubDepartments { get; set; } = true;
    /// <summary>周期内有该组生效分配的员工；与部门筛选取交集。</summary>
    public Guid? AttendanceGroupId { get; set; }
    /// <summary>非空时只看这些员工，与其余筛选取交集。</summary>
    public List<Guid> EmployeeIds { get; set; } = new();
}
