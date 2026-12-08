using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Directory;

/// <summary>员工的在职状态与入离职日期。</summary>
[Serializable]
public class EmploymentDto
{
    public DateOnly? HireDate { get; set; }
    public DateOnly? LeaveDate { get; set; }
    public EmployeeStatus Status { get; set; }
    /// <summary>离职日期按企微打卡接口查不到账号（301023）推断，记发现当天，待花名册或 HR 确认。</summary>
    public bool IsLeaveInferred { get; set; }
    /// <summary>与该周期相交的任职区间，按时间先后。</summary>
    public List<EmploymentSpanDto> Spans { get; set; } = new();
}
