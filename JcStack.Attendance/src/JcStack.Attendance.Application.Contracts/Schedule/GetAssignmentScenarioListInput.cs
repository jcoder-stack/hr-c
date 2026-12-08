using System;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class GetAssignmentScenarioListInput
{
    public AssignmentScenario Scenario { get; set; }
    /// <summary>限定到该部门及其子部门的员工；留空即全员。</summary>
    public Guid? DepartmentId { get; set; }
    /// <summary>ExpiringSoon 场景的「几天内到期」，无默认值，该场景必填。</summary>
    public int? ExpiringWithinDays { get; set; }
}
