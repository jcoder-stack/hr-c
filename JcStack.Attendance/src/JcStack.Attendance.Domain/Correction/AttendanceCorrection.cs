using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Correction;

/// <summary>
/// HR 的一条人工纠正。没有 Update：记错了只能作废再建，追查看到的永远是「当时谁按什么理由做了什么」。
/// 核算不读这张表的数字，只读它派生出的打卡 / 假勤单与豁免标志。
/// </summary>
public class AttendanceCorrection : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual CorrectionKind Kind { get; private set; }
    public virtual DateOnly DateFrom { get; private set; }
    public virtual DateOnly DateTo { get; private set; }
    /// <summary>按 Kind 解读的载荷 JSON，见 <see cref="CorrectionPayloads"/>。</summary>
    public virtual string Payload { get; private set; } = null!;
    public virtual string Reason { get; private set; } = null!;
    public virtual CorrectionStatus Status { get; private set; }
    public virtual string? RevokedReason { get; private set; }
    public virtual DateTime? RevokedAtUtc { get; private set; }
    public virtual Guid? RevokedBy { get; private set; }
    /// <summary>V1 不做审批流，留着位置等 HR 要双人复核时再用。</summary>
    public virtual Guid? ApprovedBy { get; private set; }
    public virtual Guid? DerivedPunchId { get; private set; }
    public virtual Guid? DerivedRequestId { get; private set; }

    private readonly List<CorrectionAttachment> _attachments = new();
    public virtual IReadOnlyList<CorrectionAttachment> Attachments => _attachments.AsReadOnly();

    protected AttendanceCorrection() { }

    public AttendanceCorrection(Guid id, Guid? tenantId, Guid employeeId, DateOnly dateFrom, DateOnly dateTo, CorrectionPayload payload, string reason) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        EmployeeId = employeeId;
        if (dateTo < dateFrom) throw new ArgumentOutOfRangeException(nameof(dateTo));
        DateFrom = dateFrom;
        DateTo = dateTo;
        Kind = CorrectionPayloads.KindOf(payload);
        Payload = CorrectionPayloads.Serialize(payload);
        Reason = RequireReason(reason);
        Status = CorrectionStatus.Active;
    }

    public virtual CorrectionPayload ReadPayload() => CorrectionPayloads.Deserialize(Kind, Payload);

    public virtual void LinkDerived(Guid? punchId, Guid? requestId)
    {
        DerivedPunchId = punchId;
        DerivedRequestId = requestId;
    }

    public virtual void AddAttachment(Guid id, string fileName, string contentType, long sizeBytes, string sha256, string blobName)
    {
        if (_attachments.Count >= AttendanceConsts.MaxCorrectionAttachments)
            throw new BusinessException(AttendanceErrorCodes.CorrectionAttachmentInvalid).WithData("Reason", $"最多 {AttendanceConsts.MaxCorrectionAttachments} 个");
        if (sizeBytes <= 0 || sizeBytes > AttendanceConsts.MaxCorrectionAttachmentBytes)
            throw new BusinessException(AttendanceErrorCodes.CorrectionAttachmentInvalid).WithData("Reason", $"{fileName} 大小超出 {AttendanceConsts.MaxCorrectionAttachmentBytes / 1024 / 1024} MB");
        if (!AttendanceConsts.CorrectionAttachmentContentTypes.Contains(contentType))
            throw new BusinessException(AttendanceErrorCodes.CorrectionAttachmentInvalid).WithData("Reason", $"{fileName} 类型不支持：{contentType}");
        _attachments.Add(new CorrectionAttachment(id, Id, fileName, contentType, sizeBytes, sha256, blobName));
    }

    public virtual void Revoke(Guid? userId, string reason, DateTime nowUtc)
    {
        if (Status == CorrectionStatus.Revoked) throw new BusinessException(AttendanceErrorCodes.CorrectionAlreadyRevoked);
        RevokedReason = RequireReason(reason);
        RevokedBy = userId;
        RevokedAtUtc = nowUtc;
        Status = CorrectionStatus.Revoked;
    }

    private static string RequireReason(string reason)
    {
        var trimmed = reason?.Trim();
        if (trimmed == null || trimmed.Length < AttendanceConsts.MinCorrectionReasonLength)
            throw new BusinessException(AttendanceErrorCodes.CorrectionReasonTooShort).WithData("Min", AttendanceConsts.MinCorrectionReasonLength);
        return Check.Length(trimmed, nameof(reason), AttendanceConsts.MaxRemarkLength)!;
    }
}
