using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Directory;

/// <summary>员工属于哪个部门；一个人可以属于多个，<see cref="Order"/> 保留企微导出里的先后。</summary>
public class EmployeeDepartment : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual Guid DepartmentId { get; private set; }
    public virtual int Order { get; private set; }

    protected EmployeeDepartment() { }

    public EmployeeDepartment(Guid id, Guid? tenantId, Guid employeeId, Guid departmentId, int order) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        EmployeeId = employeeId;
        DepartmentId = departmentId;
        Order = order;
    }

    internal void SetOrder(int order) => Order = order;
}
