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

public class EfCoreUnboundAccountRepository : EfCoreRepository<IAttendanceDbContext, UnboundAccount, Guid>, IUnboundAccountRepository
{
    public EfCoreUnboundAccountRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<UnboundAccount?> FindByAccountAsync(string account, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.FirstOrDefaultAsync(a => a.Account == account, GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<UnboundAccount>> GetListByAccountsAsync(IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        if (accounts.Count == 0) return new List<UnboundAccount>();
        var query = await GetQueryableAsync();
        return await query.Where(a => accounts.Contains(a.Account)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<UnboundAccount>> GetPagedListAsync(UnboundAccountStatus? status, string? filter, int skip, int take, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), status, filter)
            .OrderBy(a => a.Account)
            .Skip(skip).Take(take)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetCountAsync(UnboundAccountStatus? status, string? filter, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), status, filter).LongCountAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<UnboundAccount> ApplyFilter(IQueryable<UnboundAccount> query, UnboundAccountStatus? status, string? filter)
        => query
            .WhereIf(status.HasValue, a => a.Status == status!.Value)
            .WhereIf(!string.IsNullOrWhiteSpace(filter), a => a.Account.Contains(filter!));
}
