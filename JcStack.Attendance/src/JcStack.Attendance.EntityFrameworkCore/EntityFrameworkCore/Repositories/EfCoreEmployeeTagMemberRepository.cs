using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class EfCoreEmployeeTagMemberRepository : EfCoreRepository<IAttendanceDbContext, EmployeeTagMember, Guid>, IEmployeeTagMemberRepository
{
    public EfCoreEmployeeTagMemberRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<EmployeeTagMember>> GetListByTagAsync(Guid tagId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(m => m.TagId == tagId).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<EmployeeTagMember>> GetListByTagsAsync(IReadOnlyCollection<Guid> tagIds, CancellationToken cancellationToken = default)
    {
        if (tagIds.Count == 0) return new List<EmployeeTagMember>();
        var query = await GetQueryableAsync();
        return await query.Where(m => tagIds.Contains(m.TagId)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeTagMember>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return new List<EmployeeTagMember>();
        var query = await GetQueryableAsync();
        return await query.Where(m => m.EmployeeId != null && employeeIds.Contains(m.EmployeeId.Value)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeTagMember>> GetListByDepartmentsAsync(IReadOnlyCollection<Guid> departmentIds, CancellationToken cancellationToken = default)
    {
        if (departmentIds.Count == 0) return new List<EmployeeTagMember>();
        var query = await GetQueryableAsync();
        return await query.Where(m => m.DepartmentId != null && departmentIds.Contains(m.DepartmentId.Value)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task DeleteByTagAsync(Guid tagId, CancellationToken cancellationToken = default)
        => await DeleteAsync(m => m.TagId == tagId, cancellationToken: GetCancellationToken(cancellationToken));
}
