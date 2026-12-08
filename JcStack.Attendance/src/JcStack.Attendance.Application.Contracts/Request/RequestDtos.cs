using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Request;

[Serializable]
public abstract class ImportedRequestDtoBase : ExtensibleFullAuditedEntityDto<Guid>
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? WeComAccount { get; set; }
    public string ExternalRecordId { get; set; } = null!;
    public ImportedRequestStatus Status { get; set; }
    public Guid? ImportBatchId { get; set; }
    public DateTime? SubmittedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public string? Reason { get; set; }
    public string? Remark { get; set; }
    /// <summary>企微「审批流程」原文，驳回的单靠它说明理由。</summary>
    public string? ApprovalComment { get; set; }
    /// <summary>非空表示 HR 人工补的单。</summary>
    public Guid? CorrectionId { get; set; }
    /// <summary>HR 补的单的补单人姓名；企微来的单为空（它的创建人只是点导入的人）。补单时间看 CreationTime。</summary>
    public string? CreatorName { get; set; }
}

[Serializable]
public class LeaveRequestDto : ImportedRequestDtoBase
{
    public LeaveType LeaveType { get; set; }
    public string? Category { get; set; }
    public RequestGranularity Granularity { get; set; }
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public DayPart? StartPart { get; set; }
    public DayPart? EndPart { get; set; }
    public DateTime? StartUtc { get; set; }
    public DateTime? EndUtc { get; set; }
    /// <summary>按半天的单换算到班次上的起止（租户本地时间）；那天没有班次的一端为空。</summary>
    public DateTime? ResolvedStartLocal { get; set; }
    public DateTime? ResolvedEndLocal { get; set; }
    public string StatedText { get; set; } = null!;
    public decimal StatedDuration { get; set; }
    public DurationUnit StatedUnit { get; set; }
}

[Serializable]
public class OutingRequestDto : ImportedRequestDtoBase
{
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public string? Location { get; set; }
    public string StatedText { get; set; } = null!;
    public decimal StatedDuration { get; set; }
    public DurationUnit StatedUnit { get; set; }
}

[Serializable]
public class BusinessTripRequestDto : ImportedRequestDtoBase
{
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public DayPart StartPart { get; set; }
    public DayPart EndPart { get; set; }
    /// <summary>按半天的单换算到班次上的起止（租户本地时间）；那天没有班次的一端为空。</summary>
    public DateTime? ResolvedStartLocal { get; set; }
    public DateTime? ResolvedEndLocal { get; set; }
    public string? Destination { get; set; }
    public string StatedText { get; set; } = null!;
    public decimal StatedDuration { get; set; }
    public DurationUnit StatedUnit { get; set; }
}

[Serializable]
public class MakeupRequestDto : ImportedRequestDtoBase
{
    public DateOnly Date { get; set; }
    public PunchType? PunchType { get; set; }
    public string? SlotText { get; set; }
    public DateTime PunchTimeUtc { get; set; }
    public Guid? CreatedPunchRecordId { get; set; }
}
