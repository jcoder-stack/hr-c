using System;
using System.Collections.Generic;
using JcStack.Attendance.Schedule;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Calculation;

[Serializable]
public class AttendanceDayDto : EntityDto<Guid>
{
    public Guid EmployeeId { get; set; }
    public DateOnly Date { get; set; }
    public int ScheduleVersion { get; set; }
    public DayKind Kind { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    public Guid? ShiftId { get; set; }
    /// <summary>非空表示这天套用了某条人工纠正的判定。</summary>
    public Guid? CorrectionId { get; set; }
    /// <summary>这天是否套用了入职当天豁免。</summary>
    public bool HireDayExempt { get; set; }
    /// <summary>这天是否套用了离职当天豁免。</summary>
    public bool LeaveDayExempt { get; set; }
    /// <summary>这天的补卡次数（企微已通过的补卡加记次数的补卡纠正）。</summary>
    public int MakeupCount { get; set; }
    public List<SegmentResultDto> Segments { get; set; } = new();
    public List<AppliedRequestDto> AppliedRequests { get; set; } = new();
    public List<CalculationWarningDto> Warnings { get; set; } = new();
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
    public DateTime CalculatedAtUtc { get; set; }
    public Guid? RecalculationRunId { get; set; }
}
