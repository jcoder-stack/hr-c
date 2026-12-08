using System;
using System.Collections.Generic;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Calculation;

/// <summary>按人异常清单的查询条件。<see cref="PagedAndSortedResultRequestDto.Sorting"/> 只认 unreviewedDays、issueDays、employeeName、departmentName、attendanceGroupName（可带 desc），其余值回落到默认序（未复核多的在前）。</summary>
[Serializable]
public class GetEmployeeIssueListInput : PagedAndSortedResultRequestDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    /// <summary>多选考勤组，取并集；与 <see cref="AttendanceGroupId"/> 合并生效。</summary>
    public List<Guid> AttendanceGroupIds { get; set; } = new();
    public Guid? DepartmentId { get; set; }
    /// <summary>多选部门，取并集；与 <see cref="DepartmentId"/> 合并生效。</summary>
    public List<Guid> DepartmentIds { get; set; } = new();
    public bool IncludeSubDepartments { get; set; } = true;
    /// <summary>关键字，匹配员工姓名或工号；与部门筛选取交集。</summary>
    public string? Filter { get; set; }
    /// <summary>false 只留还有未复核天数的人，true 只留已全部复核的人，为空表示不筛。</summary>
    public bool? Reviewed { get; set; }
    /// <summary>异常类型多选，命中任一种的日才计入；为空表示不按类型筛。</summary>
    public List<AttendanceIssueFlags> IssueTypes { get; set; } = new();
    /// <summary>每行带待处理的「没排班有打卡」天数，并把只有这类排班异常、没有核算异常的人排在命中集合之后；
    /// 按类型筛或只看已全部复核时不追加。没有打卡查看权限时忽略。</summary>
    public bool IncludeOffSchedule { get; set; }
    /// <summary>每行带待处理的企微无记录天数。</summary>
    public bool IncludeWeComNoRecord { get; set; }
    /// <summary>只列有待处理「没排班有打卡」的人，天数多的在前，忽略异常类型与复核筛选和排序；没有打卡查看权限时结果为空。</summary>
    public bool OffScheduleOnly { get; set; }
}
