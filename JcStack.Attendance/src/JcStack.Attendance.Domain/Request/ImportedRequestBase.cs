using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Request;

/// <summary>企微已审批申请的公共部分。不映射为独立实体，四个子类各自独立表。</summary>
public abstract class ImportedRequestBase : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    /// <summary>企微审批编号，幂等键。</summary>
    public virtual string ExternalRecordId { get; private set; } = null!;
    public virtual ImportedRequestStatus Status { get; private set; }
    public virtual Guid? ImportBatchId { get; private set; }
    public virtual DateTime? SubmittedAtUtc { get; private set; }
    public virtual DateTime? CompletedAtUtc { get; private set; }
    public virtual string? Reason { get; private set; }
    public virtual string? Remark { get; private set; }
    /// <summary>企微「审批流程」列的原文：复核被驳回的申请时，HR 要看到审批人写了什么。</summary>
    public virtual string? ApprovalComment { get; private set; }
    /// <summary>非空表示这是 HR 人工补的单，不来自企微导入。</summary>
    public virtual Guid? CorrectionId { get; private set; }

    protected ImportedRequestBase() { }

    protected ImportedRequestBase(Guid id, Guid? tenantId, Guid employeeId, string externalRecordId, Guid? importBatchId) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        EmployeeId = employeeId;
        ExternalRecordId = Check.NotNullOrWhiteSpace(externalRecordId, nameof(externalRecordId), AttendanceConsts.MaxCodeLength);
        ImportBatchId = importBatchId;
        Status = ImportedRequestStatus.Approved;
    }

    public virtual void SetApprovalInfo(DateTime? submittedAtUtc, DateTime? completedAtUtc, string? reason, string? remark, string? approvalComment = null)
    {
        SubmittedAtUtc = submittedAtUtc;
        CompletedAtUtc = completedAtUtc;
        Reason = Check.Length(reason, nameof(reason), AttendanceConsts.MaxRemarkLength);
        Remark = Check.Length(remark, nameof(remark), AttendanceConsts.MaxRemarkLength);
        ApprovalComment = Check.Length(approvalComment, nameof(approvalComment), AttendanceConsts.MaxRemarkLength);
    }

    /// <summary>只改完成时间：「旧导出」门槛按它判断库内状态是否比导入行新。</summary>
    public virtual void SetCompletedAt(DateTime? completedAtUtc) => CompletedAtUtc = completedAtUtc;

    public virtual void SetStatus(ImportedRequestStatus status) => Status = status;
    public virtual void Revoke() => SetStatus(ImportedRequestStatus.Revoked);
    public virtual void Reapprove() => SetStatus(ImportedRequestStatus.Approved);
    public virtual void LinkCorrection(Guid? correctionId) => CorrectionId = correctionId;
}
