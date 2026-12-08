using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Calculation;

/// <summary>按日异常清单的查询条件。<see cref="PagedAndSortedResultRequestDto.Sorting"/> 只认 date、employeeName、departmentName、attendanceGroupName（可带 desc），其余值回落到默认序。</summary>
[Serializable]
public class GetIssueListInput : PagedAndSortedResultRequestDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    /// <summary>多选考勤组，取并集；与 <see cref="AttendanceGroupId"/> 合并生效。</summary>
    public List<Guid> AttendanceGroupIds { get; set; } = new();
    public Guid? EmployeeId { get; set; }
    public IssueStatus? Status { get; set; }
    /// <summary>按是否已复核筛选；为空表示不筛。</summary>
    public bool? Reviewed { get; set; }
    public Guid? DepartmentId { get; set; }
    /// <summary>多选部门，取并集；与 <see cref="DepartmentId"/> 合并生效。</summary>
    public List<Guid> DepartmentIds { get; set; } = new();
    public bool IncludeSubDepartments { get; set; } = true;
    /// <summary>关键字，匹配员工姓名或工号；与部门 / 员工筛选取交集。</summary>
    public string? Filter { get; set; }
    /// <summary>异常类型多选，命中任一种的日才返回；为空表示不按类型筛。</summary>
    public List<AttendanceIssueFlags> IssueTypes { get; set; } = new();
}
