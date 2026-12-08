using System;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class GetSetupIssueListInput
{
    public SetupIssueType? Type { get; set; }
    public Guid? DepartmentId { get; set; }
    public bool IncludeSubDepartments { get; set; } = true;
    public Guid? EmployeeId { get; set; }
}
