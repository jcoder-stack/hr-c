using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class GetEmployeeAssignmentListInput : PagedAndSortedResultRequestDto
{
    /// <summary>关键字，匹配员工姓名或工号。</summary>
    public string? Filter { get; set; }
    public Guid? EmployeeId { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    public DateOnly? ActiveOn { get; set; }
    /// <summary>按员工当前所属部门筛选，含子部门。</summary>
    public Guid? DepartmentId { get; set; }
    public AssignmentSource? Source { get; set; }
}
