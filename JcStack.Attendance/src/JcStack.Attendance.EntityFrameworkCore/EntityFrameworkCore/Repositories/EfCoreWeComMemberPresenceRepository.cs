using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Sync;

public class EfCoreWeComMemberPresenceRepository : EfCoreRepository<IAttendanceDbContext, WeComMemberPresence, Guid>, IWeComMemberPresenceRepository
{
    public EfCoreWeComMemberPresenceRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<WeComMemberPresence>> GetAllAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<DateTime?> GetEarliestFirstSeenAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).MinAsync(p => (DateTime?)p.FirstSeenAtUtc, GetCancellationToken(cancellationToken));

    public virtual async Task<List<WeComMemberPresence>> GetByAccountsAsync(IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        if (accounts.Count == 0) return new List<WeComMemberPresence>();
        return await (await GetQueryableAsync()).Where(p => accounts.Contains(p.Account)).ToListAsync(GetCancellationToken(cancellationToken));
    }
}
