using System;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Calculation;

[Serializable]
public class IssueDto : ExtensibleObject
{
    public Guid AttendanceDayId { get; set; }
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = null!;
    public string? WeComAccount { get; set; }
    /// <summary>员工所在部门，取 Department 主数据的名字。</summary>
    public string? DepartmentName { get; set; }
    /// <summary>这一天生效的考勤组名；未排进任何组时为空。</summary>
    public string? AttendanceGroupName { get; set; }
    public DateOnly Date { get; set; }
    public AttendanceIssueFlags IssueFlags { get; set; }
    public int AbsentMinutes { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public DateTime MakeupDeadlineUtc { get; set; }
    public IssueStatus Status { get; set; }
    /// <summary>这天有生效中的人工纠正，HR 已经处理过。</summary>
    public bool Reviewed { get; set; }
    /// <summary>复核方式：改过数字（含豁免）、只确认无误或未复核；纠正与确认并存时算纠正。</summary>
    public ReviewKind ReviewKind { get; set; }
}
