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

namespace JcStack.Attendance.Punch;

public class EfCorePunchRecordRepository : EfCoreRepository<IAttendanceDbContext, PunchRecord, Guid>, IPunchRecordRepository
{
    private static readonly string[] SortFields = { nameof(PunchRecord.PunchTimeUtc), nameof(PunchRecord.Kind), nameof(PunchRecord.Source), nameof(PunchRecord.CreationTime) };

    public EfCorePunchRecordRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<PunchRecord?> FindByExternalIdAsync(PunchSource source, string externalRecordId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).FirstOrDefaultAsync(x => x.Source == source && x.ExternalRecordId == externalRecordId, GetCancellationToken(cancellationToken));

    public virtual async Task<PunchRecord?> FindByExternalRecordIdAsync(Guid employeeId, string externalRecordId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).FirstOrDefaultAsync(x => x.EmployeeId == employeeId && x.ExternalRecordId == externalRecordId, GetCancellationToken(cancellationToken));

    public virtual async Task<List<PunchRecord>> GetListByExternalIdsAsync(PunchSource source, IReadOnlyCollection<string> externalRecordIds, CancellationToken cancellationToken = default)
    {
        var ids = externalRecordIds.ToList();
        if (ids.Count == 0) return new List<PunchRecord>();
        return await (await GetQueryableAsync()).Where(x => x.Source == source && ids.Contains(x.ExternalRecordId)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<PunchRecord>> GetListAsync(Guid? employeeId, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<Guid>? keywordEmployeeIds = null, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), employeeId, fromUtc, toUtc, keywordEmployeeIds)
            .OrderBy(x => x.PunchTimeUtc)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<PunchRecord>> GetPagedListAsync(Guid? employeeId, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<Guid>? keywordEmployeeIds, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), employeeId, fromUtc, toUtc, keywordEmployeeIds)
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, nameof(PunchRecord.PunchTimeUtc)))
            // 同一时刻的多条卡很常见（多人、或一人多打），排序键不唯一时页边界会重复或漏行
            .ThenBy(x => x.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetCountAsync(Guid? employeeId, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<Guid>? keywordEmployeeIds, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), employeeId, fromUtc, toUtc, keywordEmployeeIds).LongCountAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<PunchRecord> ApplyFilter(IQueryable<PunchRecord> query, Guid? employeeId, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<Guid>? keywordEmployeeIds)
    {
        var keywordIds = keywordEmployeeIds?.ToList();
        return query
            .Where(x => x.PunchTimeUtc >= fromUtc && x.PunchTimeUtc < toUtc)
            .WhereIf(employeeId.HasValue, x => x.EmployeeId == employeeId)
            .WhereIf(keywordIds != null, x => keywordIds!.Contains(x.EmployeeId));
    }

    public virtual async Task<List<PunchRecord>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        if (ids.Count == 0) return new List<PunchRecord>();
        return await (await GetQueryableAsync())
            .Where(x => ids.Contains(x.EmployeeId) && x.PunchTimeUtc >= fromUtc && x.PunchTimeUtc < toUtc)
            .OrderBy(x => x.PunchTimeUtc)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<HashSet<DateTime>> GetExistingMinutesAsync(Guid employeeId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var times = await (await GetQueryableAsync())
            .Where(x => x.EmployeeId == employeeId && x.PunchTimeUtc >= fromUtc && x.PunchTimeUtc < toUtc)
            .Select(x => x.PunchTimeUtc)
            .ToListAsync(GetCancellationToken(cancellationToken));
        return times.Select(t => new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, t.Kind)).ToHashSet();
    }

    public virtual async Task<Dictionary<Guid, HashSet<DateTime>>> GetExistingMinutesAsync(IReadOnlyCollection<Guid> employeeIds, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        if (ids.Count == 0) return new Dictionary<Guid, HashSet<DateTime>>();
        var rows = await (await GetQueryableAsync())
            .Where(x => ids.Contains(x.EmployeeId) && x.PunchTimeUtc >= fromUtc && x.PunchTimeUtc < toUtc)
            .Select(x => new { x.EmployeeId, x.PunchTimeUtc })
            .ToListAsync(GetCancellationToken(cancellationToken));
        return rows.GroupBy(r => r.EmployeeId).ToDictionary(g => g.Key,
            g => g.Select(r => new DateTime(r.PunchTimeUtc.Year, r.PunchTimeUtc.Month, r.PunchTimeUtc.Day, r.PunchTimeUtc.Hour, r.PunchTimeUtc.Minute, 0, r.PunchTimeUtc.Kind)).ToHashSet());
    }

    public virtual async Task<List<ApiSyncedPunch>> GetApiSyncedAsync(IReadOnlyCollection<Guid> employeeIds, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        return await (await GetQueryableAsync()).AsNoTracking()
            .Where(x => x.IsApiSynced && ids.Contains(x.EmployeeId) && x.PunchTimeUtc >= fromUtc && x.PunchTimeUtc < toUtc)
            .Select(x => new ApiSyncedPunch(x.Id, x.EmployeeId, x.ExternalRecordId, x.PunchTimeUtc))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
    {
        var items = await (await GetQueryableAsync()).Where(x => x.ImportBatchId == importBatchId).ToListAsync(GetCancellationToken(cancellationToken));
        await DeleteManyAsync(items, cancellationToken: cancellationToken);
    }

    public virtual async Task DeleteByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        var list = ids.ToList();
        if (list.Count == 0) return;
        var items = await (await GetQueryableAsync()).Where(x => list.Contains(x.Id)).ToListAsync(GetCancellationToken(cancellationToken));
        await DeleteManyAsync(items, cancellationToken: cancellationToken);
    }

    public virtual async Task<List<Guid>> GetEmployeeIdsWithPunchesAsync(DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds?.ToList();
        return await (await GetQueryableAsync())
            .Where(x => x.PunchTimeUtc >= fromUtc && x.PunchTimeUtc < toUtc)
            .WhereIf(ids != null, x => ids!.Contains(x.EmployeeId))
            .Select(x => x.EmployeeId).Distinct().ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<Dictionary<Guid, DateTime>> GetLastPunchTimesAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return new Dictionary<Guid, DateTime>();
        var ids = employeeIds.ToList();
        return await (await GetQueryableAsync())
            .Where(x => ids.Contains(x.EmployeeId))
            .GroupBy(x => x.EmployeeId)
            .Select(g => new { g.Key, Last = g.Max(x => x.PunchTimeUtc) })
            .ToDictionaryAsync(x => x.Key, x => x.Last, GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Guid>> GetImportBatchIdsAsync(Guid employeeId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.EmployeeId == employeeId && x.ImportBatchId != null)
            .Select(x => x.ImportBatchId!.Value).Distinct().ToListAsync(GetCancellationToken(cancellationToken));
}
