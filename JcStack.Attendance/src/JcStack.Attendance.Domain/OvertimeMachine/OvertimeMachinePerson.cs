using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;
using Volo.Abp;
using Volo.Abp.Domain.Entities.Auditing;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.OvertimeMachine;

/// <summary>加班机上的一个人：机器工号 + 机器姓名；同一工号换了姓名是另一条。对应员工之前只存卡不统计。</summary>
public class OvertimeMachinePerson : FullAuditedAggregateRoot<Guid>, IMultiTenant
{
    public virtual Guid? TenantId { get; protected set; }
    public virtual string MachineNo { get; private set; } = null!;
    public virtual string MachineName { get; private set; } = null!;
    public virtual Guid? EmployeeId { get; private set; }
    /// <summary>HR 清除过对应：不再按姓名自动对应，直到 HR 重新选定员工。</summary>
    public virtual bool AutoAssignBlocked { get; private set; }

    protected OvertimeMachinePerson() { }

    public OvertimeMachinePerson(Guid id, Guid? tenantId, string machineNo, string machineName) : base(id)
    {
        TenantId = tenantId;
        MachineNo = Check.NotNullOrWhiteSpace(machineNo, nameof(machineNo), AttendanceConsts.MaxCodeLength);
        MachineName = Check.NotNullOrWhiteSpace(machineName, nameof(machineName), AttendanceConsts.MaxNameLength);
    }

    /// <summary>HR 选定员工；传空即清除对应，之后也不再自动对应。</summary>
    public virtual void AssignEmployee(Guid? employeeId)
    {
        EmployeeId = employeeId;
        AutoAssignBlocked = employeeId == null;
    }

    /// <summary>按姓名能自动对应到的员工：还没对应、HR 没清除过，且同名员工恰好一人；否则为空。</summary>
    public virtual Guid? FindAutoAssignee(IEnumerable<Employee> employees)
    {
        if (EmployeeId != null || AutoAssignBlocked) return null;
        var sameName = employees.Where(e => e.Name == MachineName).Take(2).ToList();
        return sameName.Count == 1 ? sameName[0].Id : null;
    }
}
