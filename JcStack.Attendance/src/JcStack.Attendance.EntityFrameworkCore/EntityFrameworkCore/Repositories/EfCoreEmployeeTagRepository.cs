using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class EfCoreEmployeeTagRepository : EfCoreRepository<IAttendanceDbContext, EmployeeTag, Guid>, IEmployeeTagRepository
{
    private static readonly string[] SortFields = { nameof(EmployeeTag.Name), nameof(EmployeeTag.IsActive), nameof(EmployeeTag.Description), nameof(EmployeeTag.CreationTime) };

    public EfCoreEmployeeTagRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<EmployeeTag>> GetListByKeywordAsync(string? filter, bool activeOnly = false, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), filter, activeOnly)
            .OrderBy(t => t.Name)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<EmployeeTag>> GetPagedListAsync(string? filter, bool activeOnly, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), filter, activeOnly)
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, nameof(EmployeeTag.Name)))
            .ThenBy(t => t.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetCountAsync(string? filter, bool activeOnly, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), filter, activeOnly).LongCountAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<EmployeeTag> ApplyFilter(IQueryable<EmployeeTag> query, string? filter, bool activeOnly)
        => query
            .WhereIf(!string.IsNullOrWhiteSpace(filter), t => t.Name.Contains(filter!))
            .WhereIf(activeOnly, t => t.IsActive);

    public virtual async Task<List<EmployeeTag>> GetListByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0) return new List<EmployeeTag>();
        var query = await GetQueryableAsync();
        return await query.Where(t => ids.Contains(t.Id)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<bool> NameExistsAsync(string name, Guid? exceptId = null, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.AnyAsync(t => t.Name == name && (exceptId == null || t.Id != exceptId), GetCancellationToken(cancellationToken));
    }
}
