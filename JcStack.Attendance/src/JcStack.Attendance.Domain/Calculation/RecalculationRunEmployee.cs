using System;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Calculation;

/// <summary>某次重算 Run 内某个员工是否已处理过的幂等标记；(RunId, EmployeeId) 唯一，存在即表示该员工在这个 Run 里已经跑过。</summary>
public class RecalculationRunEmployee : Entity<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual Guid RunId { get; private set; }
    public virtual Guid EmployeeId { get; private set; }
    public virtual DateTime CompletedAtUtc { get; private set; }

    protected RecalculationRunEmployee() { }

    public RecalculationRunEmployee(Guid id, Guid? tenantId, Guid runId, Guid employeeId, DateTime completedAtUtc) : base(id)
    {
        TenantId = tenantId ?? TenantId;
        RunId = runId; EmployeeId = employeeId; CompletedAtUtc = completedAtUtc;
    }
}
