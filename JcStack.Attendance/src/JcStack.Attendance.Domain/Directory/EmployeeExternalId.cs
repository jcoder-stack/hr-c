using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Directory;

public class EmployeeExternalId : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual ExternalIdProvider Provider { get; private set; }
    public virtual string Value { get; private set; } = null!;
    /// <summary>绑定来源；存量行迁移后统一记为 Legacy，因为真实来源已无从考证。</summary>
    public virtual ExternalIdBindingSource BindingSource { get; private set; }
    /// <summary>绑定时企微导出里的原始姓名（保留括号注记，不做规整），仅供核对，不参与匹配。</summary>
    public virtual string? MatchedName { get; private set; }
    public virtual DateTime? BoundAt { get; private set; }
    public virtual Guid? BoundBy { get; private set; }

    protected EmployeeExternalId() { }

    public EmployeeExternalId(Guid id, Guid? tenantId, Guid employeeId, ExternalIdProvider provider, string value,
        ExternalIdBindingSource bindingSource = ExternalIdBindingSource.Legacy, string? matchedName = null,
        DateTime? boundAt = null, Guid? boundBy = null) : base(id)
    {
        TenantId = tenantId ?? TenantId;   // 显式租户优先，否则保留 ABP 自动填充
        EmployeeId = employeeId;
        Provider = provider;
        Value = Check.NotNullOrWhiteSpace(value, nameof(value), AttendanceConsts.MaxCodeLength);
        BindingSource = bindingSource;
        MatchedName = Check.Length(matchedName, nameof(matchedName), AttendanceConsts.MaxNameLength);
        BoundAt = boundAt;
        BoundBy = boundBy;
    }
}
