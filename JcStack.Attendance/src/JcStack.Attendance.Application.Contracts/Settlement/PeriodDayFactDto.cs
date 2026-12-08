using System;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

/// <summary>一人一天的核算事实，不含任何解释；时刻均为 UTC。</summary>
[Serializable]
public class PeriodDayFactDto
{
    public Guid EmployeeId { get; set; }
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    public DateOnly Date { get; set; }
    public DayKind Kind { get; set; }
    /// <summary>这天按哪种方式核算；全勤推定与人工核算的天没有打卡也不说明人没来。</summary>
    public SettlementMode SettlementMode { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    public Guid? ShiftId { get; set; }
    /// <summary>这天的排班由什么决定（个人 / 组例外排班、节假日日历、考勤组作息）；没有排班行时为 null。</summary>
    public ScheduleDecidedBy? DecidedBy { get; set; }
    public int ScheduledMinutes { get; set; }
    public int PunchCount { get; set; }
    /// <summary>首段的班次名义起点；无段时为 null。</summary>
    public DateTime? PlannedStartUtc { get; set; }
    /// <summary>末段的班次名义终点；无段时为 null。</summary>
    public DateTime? PlannedEndUtc { get; set; }
    /// <summary>首段当天的应到时刻；弹性班按到岗推算，与名义起点不同。无段时为 null。</summary>
    public DateTime? ExpectedStartUtc { get; set; }
    /// <summary>末段当天的应走时刻；弹性班按到岗推算，与名义终点不同。无段时为 null。</summary>
    public DateTime? ExpectedEndUtc { get; set; }
    public DateTime? FirstCheckInUtc { get; set; }
    public DateTime? LastCheckOutUtc { get; set; }
    public AttendanceIssueFlags IssueFlags { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public int AbsentMinutes { get; set; }
    public int LeaveMinutes { get; set; }
    public int OutingMinutes { get; set; }
    public int BusinessTripMinutes { get; set; }
    /// <summary>这天的结果套用了人工纠正。</summary>
    public bool Corrected { get; set; }
}
