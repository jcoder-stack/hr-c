using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;

namespace JcStack.Attendance.Settlement;

/// <summary>异常导出的筛选，字段与按日异常清单 <see cref="GetIssueListInput"/> 一一对应；周期由路由给出，起止日期只在周期内收窄。</summary>
[Serializable]
public class GetIssueExportInput
{
    /// <summary>起始日期，早于周期首日或为空按周期首日。</summary>
    public DateOnly? From { get; set; }
    /// <summary>截止日期，晚于周期末日或为空按周期末日。</summary>
    public DateOnly? To { get; set; }
    public Guid? DepartmentId { get; set; }
    /// <summary>多选部门，取并集；与 <see cref="DepartmentId"/> 合并生效。</summary>
    public List<Guid> DepartmentIds { get; set; } = new();
    public bool IncludeSubDepartments { get; set; } = true;
    public Guid? AttendanceGroupId { get; set; }
    /// <summary>多选考勤组，取并集；与 <see cref="AttendanceGroupId"/> 合并生效。</summary>
    public List<Guid> AttendanceGroupIds { get; set; } = new();
    public Guid? EmployeeId { get; set; }
    /// <summary>异常类型多选，命中任一种的日才导出；为空表示不按类型筛。</summary>
    public List<AttendanceIssueFlags> IssueTypes { get; set; } = new();
    /// <summary>按当天是否已复核筛选；为空表示不筛。</summary>
    public bool? Reviewed { get; set; }
    /// <summary>补卡状态；未设补卡时限的日子一直可补，算作 <see cref="IssueStatus.Open"/>。</summary>
    public IssueStatus? Status { get; set; }
}
