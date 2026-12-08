using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Settlement;

/// <summary>结算周期。封账后本周期的重算、导入入库与重新汇总都被拒绝；重开后恢复，再次封账时重新汇总定格。</summary>
public class AttendancePeriod : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string Code { get; private set; } = null!;
    public virtual DateOnly DateFrom { get; private set; }
    public virtual DateOnly DateTo { get; private set; }
    public virtual PeriodStatus Status { get; private set; }
    public virtual DateTime? ClosedAtUtc { get; private set; }
    public virtual Guid? ClosedBy { get; private set; }
    public virtual DateTime? ReopenedAtUtc { get; private set; }
    public virtual Guid? ReopenedBy { get; private set; }
    public virtual string? ReopenReason { get; private set; }
    public virtual DateTime? SummarizedAtUtc { get; private set; }
    public virtual int SummarizedEmployees { get; private set; }
    public virtual int? StandardWorkdayMinutesSnapshot { get; private set; }

    public virtual bool IsClosed => Status == PeriodStatus.Closed;

    protected AttendancePeriod() { }

    public AttendancePeriod(Guid id, Guid? tenantId, string code, DateOnly from, DateOnly to) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        Code = Check.NotNullOrWhiteSpace(code, nameof(code), AttendanceConsts.PeriodCodeLength);
        if (to < from) throw new ArgumentException("周期结束日早于开始日", nameof(to));
        DateFrom = from; DateTo = to;
        Status = PeriodStatus.Open;
    }

    public virtual void Close(Guid? userId, DateTime nowUtc, int standardWorkdayMinutes)
    {
        if (IsClosed) throw new BusinessException(AttendanceErrorCodes.PeriodAlreadyClosed).WithData("Code", Code);
        Status = PeriodStatus.Closed; ClosedAtUtc = nowUtc; ClosedBy = userId; StandardWorkdayMinutesSnapshot = standardWorkdayMinutes;
    }

    public virtual void Reopen(Guid? userId, string reason, DateTime nowUtc)
    {
        if (!IsClosed) throw new BusinessException(AttendanceErrorCodes.PeriodNotClosed).WithData("Code", Code);
        if (string.IsNullOrWhiteSpace(reason)) throw new BusinessException(AttendanceErrorCodes.PeriodReasonRequired);
        Status = PeriodStatus.Reopened; ReopenedAtUtc = nowUtc; ReopenedBy = userId; ReopenReason = Check.Length(reason.Trim(), nameof(reason), AttendanceConsts.MaxRemarkLength);
    }

    public virtual void MarkSummarized(DateTime nowUtc, int employees) { SummarizedAtUtc = nowUtc; SummarizedEmployees = employees; }
}
