using System;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Calculation;

/// <summary>一行一个人的异常汇总。一天可能同时命中多种类型，各类型天数之和可能大于 <see cref="IssueDays"/>。</summary>
[Serializable]
public class EmployeeIssueSummaryDto : ExtensibleObject
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeNo { get; set; }
    public string EmployeeName { get; set; } = null!;
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    /// <summary>区间内覆盖天数最多的那个考勤组，与月报快照同一条规则；区间内没有分配时为空。</summary>
    public string? AttendanceGroupName { get; set; }
    public int IssueDays { get; set; }
    /// <summary>有生效中的人工纠正的天数，与按日视图的 Reviewed 同一口径。</summary>
    public int ReviewedDays { get; set; }
    /// <summary>已复核天数里只有「确认无误」、没有改过数字的那部分；一天既有纠正又有确认时算纠正。</summary>
    public int ConfirmedDays { get; set; }
    public int UnreviewedDays { get; set; }
    public int AbsentDays { get; set; }
    public int LateDays { get; set; }
    public int EarlyLeaveDays { get; set; }
    public int MissingCheckInDays { get; set; }
    public int MissingCheckOutDays { get; set; }
    public int ShiftMismatchDays { get; set; }
    /// <summary>待处理的「没排班有打卡」天数（标过已核对的不算），与排班异常页同一判定；只在请求带 IncludeOffSchedule 或 OffScheduleOnly 时填。</summary>
    public int OffSchedulePendingDays { get; set; }
    /// <summary>待处理的企微无记录天数（<see cref="GetEmployeeIssueListInput.From"/> 所在周期、区间之内）；只在请求带 IncludeWeComNoRecord 时填。</summary>
    public int WeComNoRecordDays { get; set; }
    /// <summary>区间内各天旷工分钟之和；<see cref="AbsentDays"/> 只是天数，旷工 1 小时也算 1 天。</summary>
    public int AbsentMinutes { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
}
