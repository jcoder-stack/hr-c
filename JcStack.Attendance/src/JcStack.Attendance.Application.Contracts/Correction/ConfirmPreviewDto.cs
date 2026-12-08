using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;

namespace JcStack.Attendance.Correction;

[Serializable]
public class ConfirmDayDto
{
    public DateOnly Date { get; set; }
    public AttendanceIssueFlags IssueFlags { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public int AbsentMinutes { get; set; }
    /// <summary>当天判定的人话，如「迟到 12 分钟、缺下班卡」。</summary>
    public string Verdict { get; set; } = null!;
    /// <summary>这天班次与打卡不符：确认即确认排班是对的，上面的数字是改按排班算后的结果。</summary>
    public bool ConfirmsSchedule { get; set; }
}

[Serializable]
public class ConfirmSkippedDayDto
{
    public DateOnly Date { get; set; }
    public ConfirmSkipReason Reason { get; set; }
}

[Serializable]
public class ConfirmPreviewDto
{
    public List<ConfirmDayDto> Confirmable { get; set; } = new();
    /// <summary>只在指定了日期时才有：被点名但不能确认的日子与原因。</summary>
    public List<ConfirmSkippedDayDto> Skipped { get; set; } = new();
}

[Serializable]
public class ConfirmResultDto
{
    public int ConfirmedCount { get; set; }
    public List<DateOnly> Dates { get; set; } = new();
}
