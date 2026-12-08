using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Schedule;

public class ScheduleOverride : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual ScheduleOverrideScope Scope { get; private set; }
    public virtual Guid TargetId { get; private set; }
    public virtual DateOnly Date { get; private set; }
    public virtual ScheduleOverrideKind Kind { get; private set; }
    public virtual Guid? ShiftId { get; private set; }
    public virtual string? Reason { get; private set; }
    /// <summary>由排班表导入建立的覆盖记下所属批次，回滚才找得到本批建了什么。</summary>
    public virtual Guid? ImportBatchId { get; private set; }
    /// <summary>由一线人员对账「以文员为准」一并排上的班记下是哪条纠正：解除那条选择时撤掉这条覆盖，HR 删掉这条覆盖时那条选择随之失效。</summary>
    public virtual Guid? CorrectionId { get; private set; }

    protected ScheduleOverride() { }

    public ScheduleOverride(Guid id, Guid? tenantId, ScheduleOverrideScope scope, Guid targetId, DateOnly date, ScheduleOverrideKind kind, Guid? shiftId, string? reason, Guid? importBatchId = null) : base(id)
    {
        TenantId = tenantId ?? TenantId;   // 显式租户优先，否则保留 ABP 自动填充
        Scope = scope; TargetId = targetId; Date = date; ImportBatchId = importBatchId; Set(kind, shiftId, reason);
    }

    public virtual ScheduleOverride LinkCorrection(Guid correctionId)
    {
        CorrectionId = correctionId;
        return this;
    }

    /// <summary>HR 把这天改排成别的，覆盖从此归 HR，不再随那条选择撤掉。</summary>
    public virtual ScheduleOverride ReleaseCorrection()
    {
        CorrectionId = null;
        return this;
    }

    public virtual ScheduleOverride Set(ScheduleOverrideKind kind, Guid? shiftId, string? reason)
    {
        Kind = kind;
        // 休息日不需要班次，即使调用方传入 shiftId 也一律清空
        ShiftId = kind == ScheduleOverrideKind.ScheduledWorkday ? shiftId : null;
        Reason = Check.Length(reason, nameof(reason), AttendanceConsts.MaxRemarkLength);
        return this;
    }
}
