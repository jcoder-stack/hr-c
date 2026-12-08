using System;
using System.Collections.Generic;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Punch;

/// <summary>某人某个本地日没排上班却打了卡。打卡只列不在任何工作日归属窗口内、也未被作废的那几张。</summary>
[Serializable]
public class UnscheduledPunchDayDto
{
    public DateOnly Date { get; set; }
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? WeComAccount { get; set; }
    public string? Departments { get; set; }
    /// <summary>当天排班行上的考勤组；没有排班行时为 null。</summary>
    public string? AttendanceGroupName { get; set; }
    /// <summary>null 表示当天没有排班行。</summary>
    public DayKind? ScheduleKind { get; set; }
    public int PunchCount { get; set; }
    public DateTime FirstPunchLocal { get; set; }
    public DateTime LastPunchLocal { get; set; }
    /// <summary>租户本地时间，升序。</summary>
    public List<DateTime> PunchTimesLocal { get; set; } = new();
    /// <summary>仅当核对记录与当前打卡一致时给出；为 null 即待处理。</summary>
    public OffScheduleReviewDto? Review { get; set; }
}
