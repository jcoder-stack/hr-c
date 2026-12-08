using System;
using System.Collections.Generic;
using System.Linq;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Schedule;

/// <summary>HR 对「没排班有打卡」某天的核对结论；记下核对时的打卡，之后打卡有变动即视为失效。</summary>
public class OffScheduleReview : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual DateOnly Date { get; private set; }
    public virtual OffScheduleReason Reason { get; private set; }
    public virtual string? Note { get; private set; }
    /// <summary>核对时的无排班打卡（租户本地时刻，升序）。</summary>
    public virtual IReadOnlyList<DateTime> Punches { get; private set; } = Array.Empty<DateTime>();

    protected OffScheduleReview() { }

    public OffScheduleReview(Guid id, Guid? tenantId, Guid employeeId, DateOnly date, OffScheduleReason reason, string? note, IReadOnlyList<DateTime> punches) : base(id)
    {
        TenantId = tenantId;
        EmployeeId = employeeId;
        Date = date;
        if (!Enum.IsDefined(reason)) throw new ArgumentOutOfRangeException(nameof(reason), reason, null);
        Reason = reason;
        var trimmed = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (reason == OffScheduleReason.Other && trimmed is null)
            throw new BusinessException(AttendanceErrorCodes.OffScheduleReviewNoteRequired);
        Note = Check.Length(trimmed, nameof(note), AttendanceConsts.MaxRemarkLength);
        Punches = Check.NotNull(punches, nameof(punches)).OrderBy(p => p).ToList();
    }

    /// <summary>当前的无排班打卡与核对时完全一致才算有效；多一张、少一张或时刻变了都要重新核对。</summary>
    public virtual bool IsCurrent(IReadOnlyList<DateTime> unscheduledLocal)
        => Punches.SequenceEqual(unscheduledLocal.OrderBy(p => p));
}
