using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Directory;

/// <summary>标签与成员的状态变更。成员增删会改变分配规则的覆盖人群，调用方改完要触发重新对账。</summary>
public class EmployeeTagManager : DomainService
{
    private readonly IEmployeeTagRepository _tags;
    private readonly IEmployeeTagMemberRepository _members;

    public EmployeeTagManager(IEmployeeTagRepository tags, IEmployeeTagMemberRepository members)
    {
        _tags = tags;
        _members = members;
    }

    public virtual async Task<EmployeeTag> CreateAsync(string name, string? description = null, CancellationToken cancellationToken = default)
    {
        await EnsureNameAvailableAsync(name, null, cancellationToken);
        return new EmployeeTag(GuidGenerator.Create(), CurrentTenant.Id, name, TagSource.Manual, externalTagId: null, description);
    }

    public virtual async Task RenameAsync(EmployeeTag tag, string name, CancellationToken cancellationToken = default)
    {
        await EnsureRenamableAsync(tag, name, cancellationToken);
        tag.SetName(name);
    }

    /// <summary>改名的校验部分，不动实体。提交前的预览走它——预览若放行了保存会拒的改名，
    /// HR 拿到的是一份存不进去的计划；而直接调用 <see cref="RenameAsync"/> 会让预览在工作单元结束时落库。</summary>
    public virtual async Task EnsureRenamableAsync(EmployeeTag tag, string name, CancellationToken cancellationToken = default)
    {
        tag.EnsureEditable();
        await EnsureNameAvailableAsync(name, tag.Id, cancellationToken);
    }

    /// <summary>加一名员工。已在标签里（直接点名）时拒绝；由部门成员带进来的人仍可再直接点名——
    /// 部门成员改了之后他要留在标签里，这是两种不同的归属。</summary>
    public virtual async Task<EmployeeTagMember> AddEmployeeAsync(EmployeeTag tag, Guid employeeId, CancellationToken cancellationToken = default)
    {
        tag.EnsureEditable();
        var existing = await _members.GetListByTagAsync(tag.Id, cancellationToken);
        if (existing.Any(m => m.EmployeeId == employeeId))
            throw new BusinessException(AttendanceErrorCodes.EmployeeTagMemberAlreadyExists);
        return EmployeeTagMember.ForEmployee(GuidGenerator.Create(), CurrentTenant.Id, tag.Id, employeeId);
    }

    public virtual async Task<EmployeeTagMember> AddDepartmentAsync(EmployeeTag tag, Guid departmentId, bool includeSubDepartments, CancellationToken cancellationToken = default)
    {
        tag.EnsureEditable();
        var existing = await _members.GetListByTagAsync(tag.Id, cancellationToken);
        if (existing.Any(m => m.DepartmentId == departmentId))
            throw new BusinessException(AttendanceErrorCodes.EmployeeTagMemberAlreadyExists);
        return EmployeeTagMember.ForDepartment(GuidGenerator.Create(), CurrentTenant.Id, tag.Id, departmentId, includeSubDepartments);
    }

    private async Task EnsureNameAvailableAsync(string name, Guid? exceptId, CancellationToken cancellationToken)
    {
        if (await _tags.NameExistsAsync(name.Trim(), exceptId, cancellationToken))
            throw new BusinessException(AttendanceErrorCodes.EmployeeTagNameAlreadyExists).WithData("Name", name);
    }
}
