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

namespace JcStack.Attendance.Policy;

public class EfCoreShiftRepository : EfCoreRepository<IAttendanceDbContext, Shift, Guid>, IShiftRepository
{
    private static readonly string[] SortFields = { nameof(Shift.Code), nameof(Shift.Name), nameof(Shift.Type), nameof(Shift.LateToleranceMinutes), nameof(Shift.EarlyLeaveToleranceMinutes), nameof(Shift.CreationTime) };

    public EfCoreShiftRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<Shift?> FindByCodeAsync(string code, bool includeDetails = true, CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.FirstOrDefaultAsync(x => x.Code == code, GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Shift>> GetListByIdsAsync(IReadOnlyCollection<Guid> ids, bool includeDetails = false, CancellationToken cancellationToken = default)
    {
        var idList = ids.ToList();
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.Where(x => idList.Contains(x.Id)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<int>> GetColorIndexesAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Select(x => x.ColorIndex).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<Shift>> GetPagedListAsync(string? filter, int skipCount, int maxResultCount, string? sorting, bool includeDetails = false, CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await ApplyFilter(query, filter)
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, nameof(Shift.Code)))
            .ThenBy(x => x.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<long> GetCountAsync(string? filter, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), filter).LongCountAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<Shift> ApplyFilter(IQueryable<Shift> query, string? filter)
        => query.WhereIf(!string.IsNullOrWhiteSpace(filter), x => x.Code.Contains(filter!) || x.Name.Contains(filter!));
}
