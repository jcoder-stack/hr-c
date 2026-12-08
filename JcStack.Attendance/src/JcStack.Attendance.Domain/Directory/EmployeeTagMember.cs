using System;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Directory;

/// <summary>标签的一条成员：一名员工，或一个部门。对应企微标签的 userlist 与 partylist——
/// 企微不把部门展开成人，我们也不，「整个部门 + 几个散人」要能原样表达。</summary>
public class EmployeeTagMember : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid TagId { get; private set; }
    public virtual Guid? EmployeeId { get; private set; }
    public virtual Guid? DepartmentId { get; private set; }

    /// <summary>仅部门成员有意义：该部门的子树是否一并算作成员。</summary>
    public virtual bool IncludeSubDepartments { get; private set; }

    protected EmployeeTagMember() { }

    private EmployeeTagMember(Guid id, Guid? tenantId, Guid tagId) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        TagId = tagId;
    }

    public static EmployeeTagMember ForEmployee(Guid id, Guid? tenantId, Guid tagId, Guid employeeId)
        => new(id, tenantId, tagId) { EmployeeId = employeeId };

    public static EmployeeTagMember ForDepartment(Guid id, Guid? tenantId, Guid tagId, Guid departmentId, bool includeSubDepartments)
        => new(id, tenantId, tagId) { DepartmentId = departmentId, IncludeSubDepartments = includeSubDepartments };

    public virtual EmployeeTagMember SetIncludeSubDepartments(bool includeSubDepartments)
    {
        if (DepartmentId == null)
            throw new BusinessException(AttendanceErrorCodes.EmployeeTagMemberNotDepartment);
        IncludeSubDepartments = includeSubDepartments;
        return this;
    }
}
