using System;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Import.Parsing;

/// <summary>四类审批文件的公共列。</summary>
public sealed record ApprovalHead(int RowNo, string ExternalRecordId, string Account, string ApplicantName, WeComApprovalStatus Status,
    DateTime? SubmittedLocal, DateTime? CompletedLocal, string? Reason, string? Remark, string? ApprovalComment = null, bool FromApi = false);

public interface IApprovalRow
{
    ApprovalHead Head { get; }
    int RowNo { get; }
    string ExternalRecordId { get; }
    string Account { get; }
    WeComApprovalStatus Status { get; }
}

public sealed record LeaveRow(ApprovalHead Head, string? Category, string LeaveTypeText, RequestGranularity Granularity, DateOnly DateFrom, DateOnly DateTo,
    DayPart? StartPart, DayPart? EndPart, DateTime? StartLocal, DateTime? EndLocal, string StatedText, decimal StatedDuration, DurationUnit StatedUnit) : IApprovalRow
{
    public int RowNo => Head.RowNo; public string ExternalRecordId => Head.ExternalRecordId; public string Account => Head.Account; public WeComApprovalStatus Status => Head.Status;
}

public sealed record OutingRow(ApprovalHead Head, DateTime StartLocal, DateTime EndLocal, string? Location, string StatedText, decimal StatedDuration, DurationUnit StatedUnit) : IApprovalRow
{
    public int RowNo => Head.RowNo; public string ExternalRecordId => Head.ExternalRecordId; public string Account => Head.Account; public WeComApprovalStatus Status => Head.Status;
}

public sealed record BusinessTripRow(ApprovalHead Head, DateOnly DateFrom, DayPart StartPart, DateOnly DateTo, DayPart EndPart, string? Destination, string StatedText, decimal StatedDuration, DurationUnit StatedUnit) : IApprovalRow
{
    public int RowNo => Head.RowNo; public string ExternalRecordId => Head.ExternalRecordId; public string Account => Head.Account; public WeComApprovalStatus Status => Head.Status;
}

/// <summary><paramref name="PunchType"/> 与 <paramref name="SlotText"/> 只作复核参考：企微当天没有班次时补卡班次为空，前缀不是上班 / 下班时类型留空。</summary>
public sealed record MakeupRow(ApprovalHead Head, DateOnly Date, PunchType? PunchType, string? SlotText, DateTime PunchLocal) : IApprovalRow
{
    public int RowNo => Head.RowNo; public string ExternalRecordId => Head.ExternalRecordId; public string Account => Head.Account; public WeComApprovalStatus Status => Head.Status;
}
