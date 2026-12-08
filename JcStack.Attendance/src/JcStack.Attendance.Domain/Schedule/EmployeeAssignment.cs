using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Schedule;

public class EmployeeAssignment : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual Guid AttendanceGroupId { get; private set; }
    public virtual DateOnly EffectiveDate { get; private set; }
    public virtual DateOnly? ExpiryDate { get; private set; }
    public virtual AssignmentSource Source { get; private set; }
    public virtual Guid? RuleId { get; private set; }
    /// <summary>覆盖考勤组的排班基准日，仅对本条分配生效；为空则跟随考勤组的基准。</summary>
    public virtual DateOnly? AnchorDate { get; private set; }
    /// <summary>由排班表导入建立的分配记下所属批次，回滚才找得到本批建了什么。</summary>
    public virtual Guid? ImportBatchId { get; private set; }

    protected EmployeeAssignment() { }
    public EmployeeAssignment(Guid id, Guid? tenantId, Guid employeeId, Guid attendanceGroupId, DateOnly effectiveDate, DateOnly? expiryDate, AssignmentSource source, Guid? ruleId, DateOnly? anchorDate = null, Guid? importBatchId = null) : base(id)
    {
        TenantId = tenantId ?? TenantId;   // 显式租户优先，否则保留 ABP 自动填充
        EmployeeId = employeeId; AttendanceGroupId = attendanceGroupId; Source = source; RuleId = ruleId; ImportBatchId = importBatchId;
        SetPeriod(effectiveDate, expiryDate);
        SetAnchorDate(anchorDate);
    }

    public virtual EmployeeAssignment SetPeriod(DateOnly effectiveDate, DateOnly? expiryDate)
    {
        if (effectiveDate < AttendanceConsts.MinEffectiveDate || (expiryDate.HasValue && expiryDate < effectiveDate))
            throw new BusinessException(AttendanceErrorCodes.AssignmentPeriodInvalid).WithData("EffectiveDate", effectiveDate).WithData("ExpiryDate", expiryDate!);
        EffectiveDate = effectiveDate; ExpiryDate = expiryDate; return this;
    }

    public virtual EmployeeAssignment SetGroup(Guid attendanceGroupId) { AttendanceGroupId = attendanceGroupId; return this; }
    public virtual EmployeeAssignment SetAnchorDate(DateOnly? anchorDate) { AnchorDate = anchorDate; return this; }
    /// <summary>把分配关闭到 <paramref name="lastDay"/>。关闭只能缩短区间：已经更早失效的分配原样保留，
    /// 否则一条 09-13~09-14 的分配会被「关到 09-15」延长成 09-13~09-15，撞上紧接其后的那条。</summary>
    public virtual EmployeeAssignment Close(DateOnly lastDay)
    {
        if (lastDay < EffectiveDate) lastDay = EffectiveDate;
        if (ExpiryDate is { } current && current < lastDay) return this;
        return SetPeriod(EffectiveDate, lastDay);
    }
    /// <summary>把生效日推到 <paramref name="firstDay"/>，给前面插进来的区间让路；失效日不变。只能往后推，往前挪会侵占前面的区间。</summary>
    public virtual EmployeeAssignment Postpone(DateOnly firstDay)
    {
        if (firstDay <= EffectiveDate)
            throw new BusinessException(AttendanceErrorCodes.AssignmentPeriodInvalid).WithData("EffectiveDate", firstDay).WithData("ExpiryDate", ExpiryDate!);
        return SetPeriod(firstDay, ExpiryDate);
    }
    public virtual bool IsActiveOn(DateOnly date) => date >= EffectiveDate && (!ExpiryDate.HasValue || date <= ExpiryDate.Value);
    public virtual bool Overlaps(DateOnly from, DateOnly? to) => from <= (ExpiryDate ?? DateOnly.MaxValue) && (to ?? DateOnly.MaxValue) >= EffectiveDate;
}
