using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Schedule;

/// <summary>批量分配提交前的影响面。<see cref="Rejected"/> 非空时这一批不会被执行，其余几项为空。</summary>
[Serializable]
public class BatchAssignmentPlanDto
{
    public List<BatchAssignmentChangeDto> Create { get; set; } = new();
    public List<BatchAssignmentChangeDto> TruncateManual { get; set; } = new();
    public List<BatchAssignmentChangeDto> DeleteManual { get; set; } = new();
    /// <summary>延伸到新区间之后的手工分配，生效日推到新区间结束的次日。</summary>
    public List<BatchAssignmentChangeDto> PostponeManual { get; set; } = new();
    /// <summary>新区间落在一条手工分配中间时，原分配在新区间之后那段另起的一条（尚无 <see cref="BatchAssignmentChangeDto.AssignmentId"/>）；
    /// 之前那段在 <see cref="TruncateManual"/> 里。</summary>
    public List<BatchAssignmentChangeDto> SplitManual { get; set; } = new();
    /// <summary>会被新的手工分配压住的规则分配；它们本身不被改动。</summary>
    public List<BatchAssignmentChangeDto> OverrideRule { get; set; } = new();
    /// <summary><see cref="OverrideRule"/> 按员工去重后的人数。</summary>
    public int OverrideRuleEmployeeCount { get; set; }
    /// <summary>与已有手工分配重叠、又不允许截断，因而导致整批被拒的人。</summary>
    public List<BatchAssignmentChangeDto> Rejected { get; set; } = new();
}

/// <summary>批量分配影响到的一个人与一条分配。区间是变更之后的区间；新建项没有 <see cref="AssignmentId"/>。</summary>
[Serializable]
public class BatchAssignmentChangeDto
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? EmployeeNo { get; set; }
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    public Guid? AssignmentId { get; set; }
    public Guid AttendanceGroupId { get; set; }
    public string? AttendanceGroupName { get; set; }
    public Guid? RuleId { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
}
