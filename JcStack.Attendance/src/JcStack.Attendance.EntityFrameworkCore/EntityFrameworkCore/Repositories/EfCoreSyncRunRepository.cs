using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Sync;

public class EfCoreSyncRunRepository : EfCoreAggregateRepository<SyncRun>, ISyncRunRepository
{
    public EfCoreSyncRunRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public override async Task<IQueryable<SyncRun>> WithDetailsAsync() => (await GetQueryableAsync()).Include(x => x.Items);

    public virtual async Task<SyncRun?> FindLatestAsync(SyncSource source, SyncMode? mode, SyncRunStatus[]? statuses, CancellationToken cancellationToken = default)
    {
        var query = (await WithDetailsAsync()).Where(x => x.Source == source);
        if (mode is { } m) query = query.Where(x => x.Mode == m);
        if (statuses != null) query = query.Where(x => statuses.Contains(x.Status));
        return await query.OrderByDescending(x => x.StartedAtUtc).FirstOrDefaultAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<SyncRun?> FindLatestFinishedBeforeAsync(SyncSource source, SyncMode mode, SyncRunStatus[] statuses, DateTime beforeUtc, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.Source == source && x.Mode == mode && statuses.Contains(x.Status) && x.FinishedAtUtc != null && x.FinishedAtUtc < beforeUtc)
            .OrderByDescending(x => x.StartedAtUtc)
            .FirstOrDefaultAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<SyncRun>> GetPagedListAsync(SyncSource? source, int skipCount, int maxResultCount, CancellationToken cancellationToken = default)
        => await Filter(await GetQueryableAsync(), source).OrderByDescending(x => x.StartedAtUtc)
            .Skip(skipCount).Take(maxResultCount).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<SyncRun>> GetRunningListAsync(SyncSource source, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.Source == source && x.Status == SyncRunStatus.Running)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<SyncRun>> GetActiveListAsync(SyncSource source, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.Source == source && (x.Status == SyncRunStatus.Running || x.Status == SyncRunStatus.Queued))
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<SyncRun?> FindLatestForPeriodAsync(string periodCode, CancellationToken cancellationToken = default)
        => await (await WithDetailsAsync()).Where(x => x.PeriodCode == periodCode)
            .OrderByDescending(x => x.StartedAtUtc).FirstOrDefaultAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<SyncRun>> GetScheduledForPeriodSinceAsync(string periodCode, DateTime sinceUtc, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.PeriodCode == periodCode && x.Trigger == SyncTrigger.Scheduled && x.CreationTime >= sinceUtc)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<SyncRun?> FindLatestSucceededForPeriodAsync(string periodCode, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.PeriodCode == periodCode
                && (x.Status == SyncRunStatus.Succeeded || x.Status == SyncRunStatus.PartiallySucceeded))
            .OrderByDescending(x => x.StartedAtUtc).FirstOrDefaultAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<bool> AnySucceededForPeriodAsync(string periodCode, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).AnyAsync(x => x.PeriodCode == periodCode
            && (x.Status == SyncRunStatus.Succeeded || x.Status == SyncRunStatus.PartiallySucceeded), GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetCountAsync(SyncSource? source, CancellationToken cancellationToken = default)
        => await Filter(await GetQueryableAsync(), source).LongCountAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<HashSet<string>> GetExistingItemKeysAsync(SyncRunItemType type, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        var list = keys.ToList();
        if (list.Count == 0) return new HashSet<string>(StringComparer.Ordinal);
        var found = await (await GetDbContextAsync()).SyncRunItems
            .Where(x => x.Type == type && x.ExternalKey != null && list.Contains(x.ExternalKey))
            .Select(x => x.ExternalKey!)
            .Distinct()
            .ToListAsync(GetCancellationToken(cancellationToken));
        return new HashSet<string>(found, StringComparer.Ordinal);
    }

    private static IQueryable<SyncRun> Filter(IQueryable<SyncRun> query, SyncSource? source)
        => source is { } s ? query.Where(x => x.Source == s) : query;
}
