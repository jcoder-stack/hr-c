using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Directory;

/// <summary>员工在外部系统（企微）里被观测到的一段规则归属，按打卡导出的「所属规则」逐日合并而来。</summary>
public class EmployeeRuleSpan : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual string RuleName { get; private set; } = default!;
    /// <summary>这段日子里观测到的企微规则 id；全部来自文件导入的段为空。</summary>
    public virtual long? WeComRuleId { get; private set; }
    public virtual DateOnly DateFrom { get; private set; }
    public virtual DateOnly DateTo { get; private set; }

    protected EmployeeRuleSpan() { }

    public EmployeeRuleSpan(Guid id, Guid? tenantId, Guid employeeId, string ruleName, DateOnly from, DateOnly to) : base(id)
    {
        TenantId = tenantId;
        EmployeeId = employeeId;
        RuleName = Check.NotNullOrWhiteSpace(ruleName, nameof(ruleName)).Trim();
        Check.Length(RuleName, nameof(ruleName), AttendanceConsts.MaxExternalGroupNameLength);
        SetRange(from, to);
    }

    public virtual EmployeeRuleSpan SetRange(DateOnly from, DateOnly to)
    {
        if (to < from)
            throw new ArgumentOutOfRangeException(nameof(to), to, "DateTo cannot be earlier than DateFrom.");
        DateFrom = from;
        DateTo = to;
        return this;
    }

    public virtual EmployeeRuleSpan SetRuleId(long? weComRuleId) { WeComRuleId = weComRuleId; return this; }

    public virtual bool Covers(DateOnly date) => date >= DateFrom && date <= DateTo;
}
