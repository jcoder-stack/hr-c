using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Policy;

/// <summary>企微规则名或花名册组名在一段日期内对应哪个考勤组；同一个名字在不同时期可以对应不同的组。</summary>
public class RuleGroupMapping : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    /// <summary>登记原文；带括号的是完整名称登记，否则按去括号键对应。</summary>
    public virtual string Name { get; private set; } = default!;
    /// <summary>为空表示这条规则登记为「忽略」：那几天不按它分配考勤组。</summary>
    public virtual Guid? AttendanceGroupId { get; private set; }
    public virtual DateOnly EffectiveFrom { get; private set; }
    /// <summary>为空表示一直有效。</summary>
    public virtual DateOnly? EffectiveTo { get; private set; }
    public virtual long? WeComRuleId { get; private set; }

    protected RuleGroupMapping() { }

    public RuleGroupMapping(Guid id, Guid? tenantId, string name, Guid? attendanceGroupId, DateOnly effectiveFrom, DateOnly? effectiveTo, long? weComRuleId = null) : base(id)
    {
        TenantId = tenantId;
        Name = Check.Length(Check.NotNullOrWhiteSpace(name, nameof(name)).Trim(), nameof(name), AttendanceConsts.MaxExternalGroupNameLength)!;
        WeComRuleId = weComRuleId;
        SetGroup(attendanceGroupId);
        SetPeriod(effectiveFrom, effectiveTo);
    }

    public virtual bool IsExact => RuleNameKey.IsExact(Name);
    public virtual string NameKey => RuleNameKey.Normalize(Name);

    public virtual RuleGroupMapping SetGroup(Guid? attendanceGroupId) { AttendanceGroupId = attendanceGroupId; return this; }

    public virtual RuleGroupMapping SetPeriod(DateOnly effectiveFrom, DateOnly? effectiveTo)
    {
        if (effectiveFrom < AttendanceConsts.MinEffectiveDate || (effectiveTo.HasValue && effectiveTo < effectiveFrom))
            throw new BusinessException(AttendanceErrorCodes.RuleMappingPeriodInvalid).WithData("EffectiveFrom", effectiveFrom).WithData("EffectiveTo", effectiveTo!);
        EffectiveFrom = effectiveFrom; EffectiveTo = effectiveTo; return this;
    }

    public virtual bool IsActiveOn(DateOnly date) => EffectiveFrom <= date && (!EffectiveTo.HasValue || date <= EffectiveTo.Value);
    public virtual bool Overlaps(DateOnly from, DateOnly? to) => from <= (EffectiveTo ?? DateOnly.MaxValue) && (to ?? DateOnly.MaxValue) >= EffectiveFrom;

    /// <summary>两条登记是否指同一个名字：都是完整名称且原文相同，或都按去括号键且键相同。</summary>
    public virtual bool SameNameAs(RuleGroupMapping other)
        => IsExact == other.IsExact
           && string.Equals(IsExact ? Name : NameKey, other.IsExact ? other.Name : other.NameKey, StringComparison.OrdinalIgnoreCase);
}
