using System;

namespace JcStack.Attendance.Schedule;

/// <summary>场景查询以员工为中心：一个人一行，带上让他落进这个场景的那条分配或规则。</summary>
[Serializable]
public class AssignmentScenarioItemDto
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? EmployeeNo { get; set; }
    public string? DepartmentName { get; set; }
    public Guid? CurrentGroupId { get; set; }
    public Guid? RuleId { get; set; }
    public Guid? AssignmentId { get; set; }
    public DateOnly? ExpiryDate { get; set; }
}
