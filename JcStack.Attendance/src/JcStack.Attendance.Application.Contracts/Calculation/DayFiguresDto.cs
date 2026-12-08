using System;

namespace JcStack.Attendance.Calculation;

/// <summary>一天核算出的标量数字；纠正预览与员工逐日页用它对照「原算 / 生效」。</summary>
[Serializable]
public class DayFiguresDto
{
    public int TotalWorkMinutes { get; set; }
    public int OvertimeMinutes { get; set; }
    public int LeaveMinutes { get; set; }
    public int OutingMinutes { get; set; }
    public int BusinessTripMinutes { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public int AbsentMinutes { get; set; }
    public int ScheduledMinutes { get; set; }
    public int PunchCount { get; set; }
    public AttendanceIssueFlags IssueFlags { get; set; }
}
