using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Directory;

/// <summary>一次导入在某一天观测到的员工规则归属；规则段由未回滚批次的观测重并得到，观测才是事实。</summary>
public class EmployeeRuleObservation : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid ImportBatchId { get; private set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual DateOnly Date { get; private set; }
    public virtual string RuleName { get; private set; } = default!;
    /// <summary>企微规则 id；接口同步带，文件导入为空。企微改规则名时 id 不变，据此认出改名前后是同一条规则。</summary>
    public virtual long? WeComRuleId { get; private set; }

    protected EmployeeRuleObservation() { }

    public EmployeeRuleObservation(Guid id, Guid? tenantId, Guid importBatchId, Guid employeeId, DateOnly date, string ruleName, long? weComRuleId = null) : base(id)
    {
        TenantId = tenantId;
        ImportBatchId = importBatchId;
        EmployeeId = employeeId;
        Date = date;
        WeComRuleId = weComRuleId;
        RuleName = Check.NotNullOrWhiteSpace(ruleName, nameof(ruleName)).Trim();
        Check.Length(RuleName, nameof(ruleName), AttendanceConsts.MaxExternalGroupNameLength);
    }
}
