using System;
using System.Collections.Generic;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Schedule;

/// <summary>一条规则今天管着谁、谁被排除、谁被手工压住。<see cref="OverriddenByManual"/> 是 <see cref="Assigned"/> 的子集。</summary>
[Serializable]
public class RuleMembersDto
{
    public List<RuleMemberDto> Assigned { get; set; } = new();
    public List<RuleMemberDto> Excluded { get; set; } = new();
    public List<RuleMemberDto> OverriddenByManual { get; set; } = new();
}

[Serializable]
public class RuleMemberDto
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? EmployeeNo { get; set; }
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    /// <summary>排除名单会留着已离职的人，让使用者看见名单为什么这么长。</summary>
    public EmployeeStatus Status { get; set; }
    /// <summary>今天生效的分配所属的考勤组；手工分配优先。</summary>
    public Guid? CurrentGroupId { get; set; }
    public Guid? ManualAssignmentId { get; set; }
    public DateOnly? ExpiryDate { get; set; }
}
