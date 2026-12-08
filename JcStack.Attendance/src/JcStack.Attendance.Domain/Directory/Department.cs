using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Directory;

public class Department : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string? Code { get; private set; }
    public virtual string Name { get; private set; } = null!;
    public virtual Guid? ParentId { get; private set; }

    protected Department() { }

    public Department(Guid id, string name, Guid? parentId = null, string? code = null) : base(id)
    {
        SetName(name);
        Code = Check.Length(code, nameof(code), AttendanceConsts.MaxCodeLength);
        ParentId = parentId;
    }

    public virtual Department SetName(string name)
    {
        Name = Check.NotNullOrWhiteSpace(name, nameof(name), AttendanceConsts.MaxNameLength);
        return this;
    }

    public virtual Department SetParent(Guid? parentId)
    {
        if (parentId == Id) throw new BusinessException(AttendanceErrorCodes.DepartmentParentCycle);
        ParentId = parentId;
        return this;
    }

    public virtual Department SetCode(string? code)
    {
        Code = Check.Length(code, nameof(code), AttendanceConsts.MaxCodeLength);
        return this;
    }
}
