using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Correction;

[Serializable]
public class CorrectionAttachmentDto
{
    public Guid Id { get; set; }
    public string FileName { get; set; } = null!;
    public string ContentType { get; set; } = null!;
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = null!;
}

[Serializable]
public class CorrectionDto
{
    public Guid Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string? EmployeeNo { get; set; }
    public string? EmployeeName { get; set; }
    public string? WeComAccount { get; set; }
    public CorrectionKind Kind { get; set; }
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public string Reason { get; set; } = null!;
    public CorrectionStatus Status { get; set; }
    public string? RevokedReason { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
    public Guid? RevokedBy { get; set; }
    /// <summary>作废人显示名；宿主没装 Identity 时为空，调用方退回显示 id。</summary>
    public string? RevokedByName { get; set; }
    public Guid? CreatorId { get; set; }
    public string? CreatorName { get; set; }
    public DateTime CreationTime { get; set; }
    public Guid? DerivedPunchId { get; set; }
    public Guid? DerivedRequestId { get; set; }

    /// <summary>补打卡的时刻（本地）。</summary>
    public DateTime? PunchAtLocal { get; set; }
    public PunchKind? PunchKind { get; set; }
    /// <summary>补卡是否计入补卡次数；其他形式为空。</summary>
    public bool? CountAsMakeup { get; set; }
    /// <summary>补卡时选的上 / 下班；没选或其他形式为空。</summary>
    public PunchType? PunchSide { get; set; }
    /// <summary>作废打卡的目标卡。</summary>
    public Guid? TargetPunchId { get; set; }
    public RequestKind? RequestKind { get; set; }
    public LeaveType? LeaveType { get; set; }
    /// <summary>判定日结果豁免掉的标志。</summary>
    public AttendanceIssueFlags? ExcusedFlags { get; set; }
    /// <summary>按形式拼出的一句话说明，列表与导出直接用。</summary>
    public string Detail { get; set; } = string.Empty;

    public List<CorrectionAttachmentDto> Attachments { get; set; } = new();
}
