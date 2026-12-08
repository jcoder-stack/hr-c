using System;
using System.ComponentModel.DataAnnotations;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Correction;

/// <summary>四种形式共用一个输入；按 <see cref="Kind"/> 只读取对应的那几个字段，缺字段由应用层校验。</summary>
[Serializable]
public class CreateCorrectionDto
{
    [Required] public Guid EmployeeId { get; set; }
    [Required] public CorrectionKind Kind { get; set; }
    [Required] public DateOnly DateFrom { get; set; }
    [Required] public DateOnly DateTo { get; set; }
    /// <summary>干跑不落库也就不需要理由，必填由聚合根在新建时把关（含最短长度）。</summary>
    public string? Reason { get; set; }

    public DateTime? PunchAtLocal { get; set; }
    public PunchKind? PunchKind { get; set; }
    /// <summary>补卡是否计入补卡次数；不传按载荷的缺省处理。</summary>
    public bool? CountAsMakeup { get; set; }
    /// <summary>补的是上班卡还是下班卡；不传即不指定，这张卡不参与按打卡匹配班次。</summary>
    public PunchType? PunchSide { get; set; }

    public Guid? PunchId { get; set; }

    public RequestKind? RequestKind { get; set; }
    public LeaveType? LeaveType { get; set; }
    public RequestGranularity? Granularity { get; set; }
    public DayPart? StartPart { get; set; }
    public DayPart? EndPart { get; set; }
    public DateTime? StartLocal { get; set; }
    public DateTime? EndLocal { get; set; }
    public decimal? StatedDuration { get; set; }
    public DurationUnit? StatedUnit { get; set; }

    public AttendanceIssueFlags? ExcusedFlags { get; set; }
}
