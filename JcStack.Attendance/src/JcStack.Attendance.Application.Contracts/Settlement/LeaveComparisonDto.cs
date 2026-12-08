using System;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement;

/// <summary>一张按时刻请的假，企微统计时长与系统核算时长对照。分钟都按整张单汇总（跨天的为各天之和）。</summary>
[Serializable]
public class LeaveComparisonDto
{
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    public Guid LeaveRequestId { get; set; }
    public LeaveType LeaveType { get; set; }
    public DateTime StartLocal { get; set; }
    public DateTime EndLocal { get; set; }
    /// <summary>企微「时长」原文，如「2.5小时」。</summary>
    public string StatedText { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public int StatedMinutes { get; set; }
    /// <summary>系统按班内时段与申请口径算的分钟（不论 HR 选了哪边）。</summary>
    public int SystemMinutes { get; set; }
    /// <summary>核算实际计入的分钟：选了企微时为企微时长封顶到当天没被占的班内时间。</summary>
    public int CountedMinutes { get; set; }
    /// <summary>企微减系统。</summary>
    public int DiffMinutes { get; set; }
    public int DayCount { get; set; }
    public LeaveComparisonStatus Status { get; set; }
    /// <summary>系统核算的依据。</summary>
    public LeaveComparisonBasisDto? Basis { get; set; }
    public LeaveComparisonDecisionDto? Decision { get; set; }
    /// <summary>选过但企微之后改了时长：选择时的企微时长原文；单据因此回到待确认。</summary>
    public string? StaleStatedText { get; set; }
}

[Serializable]
public class LeaveComparisonDecisionDto
{
    public Guid CorrectionId { get; set; }
    public LeaveDurationSide Side { get; set; }
    public string? DecidedByName { get; set; }
    public DateTime DecidedAt { get; set; }
}
