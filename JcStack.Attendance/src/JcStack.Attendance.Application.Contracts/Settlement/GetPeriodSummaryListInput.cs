using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class GetPeriodSummaryListInput : PagedAndSortedResultRequestDto
{
    public Guid? EmployeeId { get; set; }
    public Guid? DepartmentId { get; set; }
    /// <summary>多部门筛选；与 <see cref="DepartmentId"/> 同时给出时取并集。</summary>
    public List<Guid> DepartmentIds { get; set; } = new();
    public bool IncludeSubDepartments { get; set; } = true;
    /// <summary>考勤组筛选：周期内有该组生效分配的员工；与部门筛选取交集。</summary>
    public Guid? AttendanceGroupId { get; set; }
    /// <summary>关键字，匹配员工姓名或工号；与部门 / 员工筛选取交集。</summary>
    public string? Filter { get; set; }
    /// <summary>只看异常日大于 0 的人。</summary>
    public bool OnlyWithIssues { get; set; }
    /// <summary>只看周期内还有未复核异常日的人；复核口径与异常清单一致（当天有生效的人工纠正即已复核）。</summary>
    public bool OnlyUnreviewed { get; set; }
}
