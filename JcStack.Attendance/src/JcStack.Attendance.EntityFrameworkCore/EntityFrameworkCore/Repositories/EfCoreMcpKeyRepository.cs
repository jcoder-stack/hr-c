using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.McpKeys;

public class EfCoreMcpKeyRepository : EfCoreRepository<IAttendanceDbContext, McpKey, Guid>, IMcpKeyRepository
{
    public EfCoreMcpKeyRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<McpKey?> FindByHashAsync(string keyHash, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).FirstOrDefaultAsync(k => k.KeyHash == keyHash, GetCancellationToken(cancellationToken));

    public virtual async Task<int> CountUsableAsync(Guid userId, DateTime now, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .CountAsync(k => k.UserId == userId && k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now), GetCancellationToken(cancellationToken));

    public virtual async Task<bool> NameInUseAsync(Guid userId, string name, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .AnyAsync(k => k.UserId == userId && k.RevokedAt == null && k.Name == name, GetCancellationToken(cancellationToken));

    public virtual async Task<List<McpKey>> GetListByUserAsync(Guid userId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(k => k.UserId == userId)
            .OrderByDescending(k => k.CreationTime).ThenBy(k => k.Id)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<McpKey>> GetPagedListAsync(Guid? userId, int skipCount, int maxResultCount, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .WhereIf(userId.HasValue, k => k.UserId == userId!.Value)
            .OrderByDescending(k => k.CreationTime).ThenBy(k => k.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetCountAsync(Guid? userId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .WhereIf(userId.HasValue, k => k.UserId == userId!.Value)
            .LongCountAsync(GetCancellationToken(cancellationToken));
}
