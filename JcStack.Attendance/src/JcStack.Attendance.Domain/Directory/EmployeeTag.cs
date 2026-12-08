using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Directory;

/// <summary>一群按考勤口径挑出来的员工。与部门树平行、不嵌套：考勤组的成员横跨几十个部门，
/// 部门树表达不了这种人群。<see cref="ExternalTagId"/> 对应企微标签的 tagid。</summary>
public class EmployeeTag : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string Name { get; private set; } = null!;
    public virtual int? ExternalTagId { get; private set; }
    public virtual TagSource Source { get; private set; }
    public virtual bool IsActive { get; private set; } = true;
    public virtual string? Description { get; private set; }

    protected EmployeeTag() { }

    public EmployeeTag(Guid id, Guid? tenantId, string name, TagSource source = TagSource.Manual, int? externalTagId = null, string? description = null) : base(id)
    {
        TenantId = tenantId ?? TenantId;   // 显式租户优先，否则保留 ABP 自动填充
        Source = source;
        ExternalTagId = externalTagId;
        SetName(name);
        SetDescription(description);
    }

    public virtual EmployeeTag SetName(string name)
    {
        Name = Check.NotNullOrWhiteSpace(name, nameof(name), AttendanceConsts.MaxNameLength).Trim();
        return this;
    }

    public virtual EmployeeTag SetDescription(string? description)
    {
        Description = Check.Length(description, nameof(description), AttendanceConsts.MaxRemarkLength);
        return this;
    }

    public virtual EmployeeTag SetActive(bool isActive)
    {
        IsActive = isActive;
        return this;
    }

    /// <summary>企微标签导入遇到同名手工标签时接管它：从此成员以企微为准、整条只读，挂在上面的规则不用重建。</summary>
    public virtual EmployeeTag AdoptFromWeCom()
    {
        Source = TagSource.WeCom;
        return this;
    }

    /// <summary>手工维护的标签才能改。企微来的整条只读（<see cref="TagSource"/>）。</summary>
    public virtual void EnsureEditable()
    {
        if (Source != TagSource.Manual)
            throw new BusinessException(AttendanceErrorCodes.EmployeeTagNotEditable).WithData("Name", Name);
    }
}
