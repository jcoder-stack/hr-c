using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class EfCoreImportBatchRepository : EfCoreAggregateRepository<ImportBatch>, IImportBatchRepository
{
    private static readonly ImportKind[] CoverageLessKinds = Enum.GetValues<ImportKind>().Where(k => !k.HasDateCoverage()).ToArray();
    private static readonly ImportKind[] NonCalculationKinds = Enum.GetValues<ImportKind>().Where(k => !k.AffectsCalculation()).ToArray();

    public EfCoreImportBatchRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public override async Task<IQueryable<ImportBatch>> WithDetailsAsync() => (await GetQueryableAsync()).Include(x => x.Rows).Include(x => x.Skips);

    public virtual async Task<List<ImportBatch>> GetPagedListAsync(ImportKind? kind, string? filter, int skipCount, int maxResultCount, ImportBatchOrigin? origin = null, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), kind, filter, origin)
            .OrderByDescending(x => x.CreationTime)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<ImportBatch?> FindLatestAsync(ImportKind kind, ImportBatchOrigin? origin = null, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.Kind == kind && x.Status == ImportBatchStatus.Imported && !x.DryRun && x.EmployeeId == null)
            .WhereIf(origin.HasValue, x => x.Origin == origin)
            .OrderByDescending(x => x.CreationTime)
            .FirstOrDefaultAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<ImportBatch?> FindLatestIntersectingAsync(ImportKind kind, DateOnly from, DateOnly to, ImportBatchOrigin? origin = null, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.Kind == kind && x.Status == ImportBatchStatus.Imported && !x.DryRun && x.EmployeeId == null)
            .WhereIf(origin.HasValue, x => x.Origin == origin)
            .Where(x => x.DataFrom != null && x.DataFrom <= to && x.DataTo >= from)
            .OrderByDescending(x => x.CreationTime)
            .FirstOrDefaultAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<DateOnly?> GetPunchDataEndAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.Kind == ImportKind.Punch && x.Status == ImportBatchStatus.Imported && !x.DryRun && x.EmployeeId == null)
            .MaxAsync(x => x.DataTo, GetCancellationToken(cancellationToken));

    public virtual async Task<DateOnly?> GetUploadedPunchDataEndAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.Kind == ImportKind.Punch && x.Status == ImportBatchStatus.Imported && !x.DryRun && x.Origin == ImportBatchOrigin.Upload)
            .MaxAsync(x => x.DataTo, GetCancellationToken(cancellationToken));

    public virtual async Task<Dictionary<Guid, DateOnly>> GetEmployeePunchDataEndsAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        if (ids.Count == 0) return new Dictionary<Guid, DateOnly>();
        var rows = await (await GetQueryableAsync())
            .Where(x => x.Kind == ImportKind.Punch && x.Status == ImportBatchStatus.Imported && !x.DryRun && x.EmployeeId != null && ids.Contains(x.EmployeeId.Value) && x.DataTo != null)
            .GroupBy(x => x.EmployeeId!.Value)
            .Select(g => new { EmployeeId = g.Key, End = g.Max(x => x.DataTo) })
            .ToListAsync(GetCancellationToken(cancellationToken));
        return rows.Where(r => r.End != null).ToDictionary(r => r.EmployeeId, r => r.End!.Value);
    }

    public virtual async Task<DateTime?> GetEmployeeLastSyncedAtAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => !x.DryRun && x.EmployeeId == employeeId && x.DataFrom != null && x.DataFrom <= to && x.DataTo >= from)
            .Select(x => (DateTime?)(x.LastModificationTime ?? x.CreationTime))
            .MaxAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<DateTime?> GetLastChangedAtAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => !x.DryRun && x.EmployeeId == null && x.DataFrom != null && x.DataFrom <= to && x.DataTo >= from)
            // 不进核算的种类，导入或回滚不需要重算；一线文员表对月汇总的影响由 GetLastFrontlineSheetChangedAtAsync 单独看
            .Where(x => !NonCalculationKinds.Contains(x.Kind))
            // 打卡批次的数据区间覆盖整个同步窗口，没有任何新增 / 更新 / 撤销的同步批次不能让周期显示需重算
            .Where(x => x.Origin != ImportBatchOrigin.Sync || x.Created + x.Updated + x.Revoked > 0)
            .Select(x => (DateTime?)(x.LastModificationTime ?? x.CreationTime))
            .MaxAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<DateTime?> GetLastFrontlineSheetChangedAtAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.Kind == ImportKind.FrontlineSheet && !x.DryRun && x.DataFrom != null && x.DataFrom <= to && x.DataTo >= from)
            .Select(x => (DateTime?)(x.LastModificationTime ?? x.CreationTime))
            .MaxAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<ImportCoverage>> GetCoverageAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var effective = (await GetQueryableAsync()).Where(x => x.Status == ImportBatchStatus.Imported && !x.DryRun && x.EmployeeId == null);
        // 没有覆盖语义的种类按「导过没有」看，数据区间与周期是否相交对它们没有意义
        var relevant = effective.Where(x => CoverageLessKinds.Contains(x.Kind) || (x.DataFrom != null && x.DataFrom <= to && x.DataTo >= from));
        var grouped = await relevant
            .GroupBy(x => x.Kind)
            .Select(g => new { Kind = g.Key, From = g.Min(x => x.DataFrom), To = g.Max(x => x.DataTo), LastAtUtc = g.Max(x => x.CreationTime) })
            .ToListAsync(GetCancellationToken(cancellationToken));
        if (grouped.Count == 0) return new List<ImportCoverage>();

        var lastAtUtcs = grouped.Select(g => g.LastAtUtc).ToList();
        var candidates = await relevant.Where(x => lastAtUtcs.Contains(x.CreationTime))
            .Select(x => new { x.Id, x.Kind, x.CreationTime })
            .ToListAsync(GetCancellationToken(cancellationToken));

        return grouped.Select(g =>
        {
            var last = candidates.First(c => c.Kind == g.Kind && c.CreationTime == g.LastAtUtc);
            var covered = g.Kind.HasDateCoverage() && g.From != null && g.To != null;
            return new ImportCoverage(g.Kind,
                covered ? Max(g.From!.Value, from) : null,
                covered ? Min(g.To!.Value, to) : null,
                last.Id, g.LastAtUtc);
        }).ToList();
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    public virtual async Task<int> GetSkipCountAsync(Guid batchId, ImportSkipReason reason, CancellationToken cancellationToken = default)
    {
        var db = await GetDbContextAsync();
        return await db.Set<ImportBatchSkip>().Where(x => x.ImportBatchId == batchId && x.Reason == reason)
            .SumAsync(x => (int?)x.Count, GetCancellationToken(cancellationToken)) ?? 0;
    }

    public virtual async Task<long> GetCountAsync(ImportKind? kind, string? filter, ImportBatchOrigin? origin = null, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), kind, filter, origin).LongCountAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<DateOnly>> GetHrRosterMonthsAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(b => b.Kind == ImportKind.HrRoster && !b.DryRun && b.Status == ImportBatchStatus.Imported
                && b.DataFrom != null && b.DataFrom <= to && b.DataTo >= from)
            .Select(b => b.DataFrom!.Value).Distinct()
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<DateOnly?> FindLatestHrRosterMonthAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(b => b.Kind == ImportKind.HrRoster && !b.DryRun && b.Status == ImportBatchStatus.Imported)
            .MaxAsync(b => b.DataFrom, GetCancellationToken(cancellationToken));

    public virtual async Task<DateOnly?> FindEarliestHrRosterMonthAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(b => b.Kind == ImportKind.HrRoster && !b.DryRun && b.Status == ImportBatchStatus.Imported)
            .MinAsync(b => b.DataFrom, GetCancellationToken(cancellationToken));

    public virtual async Task<List<ImportBatchRef>> GetImportedRefsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        var list = ids.ToList();
        if (list.Count == 0) return new List<ImportBatchRef>();
        return await (await GetQueryableAsync())
            .Where(x => list.Contains(x.Id) && x.Status == ImportBatchStatus.Imported)
            .OrderBy(x => x.CreationTime).ThenBy(x => x.Id)
            .Select(x => new ImportBatchRef(x.Id, x.FileName, x.Kind))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<ImportBatch>> GetListByIdsAsync(IReadOnlyCollection<Guid> ids, bool includeDetails = false, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0) return new List<ImportBatch>();
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.Where(x => ids.Contains(x.Id)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<ImportBatchRow>> GetBatchWarningRowsAsync(IReadOnlyCollection<Guid> batchIds, CancellationToken cancellationToken = default)
    {
        if (batchIds.Count == 0) return new List<ImportBatchRow>();
        return await (await GetDbContextAsync()).Set<ImportBatchRow>().AsNoTracking()
            .Where(r => batchIds.Contains(r.ImportBatchId) && r.RowNo == 0 && r.Outcome == ImportRowOutcome.Warning)
            .OrderBy(r => r.ImportBatchId).ThenBy(r => r.Id)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    protected virtual IQueryable<ImportBatch> ApplyFilter(IQueryable<ImportBatch> query, ImportKind? kind, string? filter, ImportBatchOrigin? origin)
        => query
            .WhereIf(kind.HasValue, x => x.Kind == kind)
            .WhereIf(origin.HasValue, x => x.Origin == origin)
            .WhereIf(!string.IsNullOrWhiteSpace(filter), x => x.FileName.Contains(filter!));
}
