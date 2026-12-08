using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Directory;

public interface IEmployeeTagMemberRepository : IBasicRepository<EmployeeTagMember, Guid>
{
    Task<List<EmployeeTagMember>> GetListByTagAsync(Guid tagId, CancellationToken cancellationToken = default);

    Task<List<EmployeeTagMember>> GetListByTagsAsync(IReadOnlyCollection<Guid> tagIds, CancellationToken cancellationToken = default);

    /// <summary>反查一名员工被哪些标签直接点名。部门成员带来的归属不在这里，要先把部门展开。</summary>
    Task<List<EmployeeTagMember>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken = default);

    /// <summary>反查哪些标签的部门成员行指向这些部门。部门变动、员工调岗后要据此找出受影响的标签。</summary>
    Task<List<EmployeeTagMember>> GetListByDepartmentsAsync(IReadOnlyCollection<Guid> departmentIds, CancellationToken cancellationToken = default);

    Task DeleteByTagAsync(Guid tagId, CancellationToken cancellationToken = default);
}
