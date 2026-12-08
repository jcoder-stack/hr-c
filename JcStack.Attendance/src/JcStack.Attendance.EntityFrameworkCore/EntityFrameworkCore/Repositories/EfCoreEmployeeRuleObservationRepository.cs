using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Import;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class EfCoreEmployeeRuleObservationRepository : EfCoreRepository<IAttendanceDbContext, EmployeeRuleObservation, Guid>, IEmployeeRuleObservationRepository
{
    public EfCoreEmployeeRuleObservationRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<DateOnly>> GetApiObservedDatesAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> excludedEmployeeIds, CancellationToken cancellationToken = default)
    {
        var excluded = excludedEmployeeIds.ToList();
        return await (await GetQueryableAsync())
            .Where(o => o.WeComRuleId != null && o.Date >= from && o.Date <= to && !excluded.Contains(o.EmployeeId))
            .Select(o => o.Date).Distinct().ToListAsync(cancellationToken);
    }

    public virtual async Task<List<EmployeeRuleObservation>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly? from = null, DateOnly? to = null,
        CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        if (ids.Count == 0) return new List<EmployeeRuleObservation>();
        var query = await GetQueryableAsync();
        return await query
            .Where(o => ids.Contains(o.EmployeeId))
            .WhereIf(from.HasValue, o => o.Date >= from!.Value)
            .WhereIf(to.HasValue, o => o.Date <= to!.Value)
            .OrderBy(o => o.Date).ThenBy(o => o.CreationTime).ThenBy(o => o.Id)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<(Guid EmployeeId, DateOnly Date)>> GetObservedDaysAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds?.ToList();
        if (ids is { Count: 0 }) return new List<(Guid EmployeeId, DateOnly Date)>();
        var rows = await (await GetQueryableAsync())
            .Where(o => o.Date >= from && o.Date <= to)
            .WhereIf(ids != null, o => ids!.Contains(o.EmployeeId))
            .Select(o => new { o.EmployeeId, o.Date }).Distinct()
            .ToListAsync(GetCancellationToken(cancellationToken));
        return rows.Select(r => (r.EmployeeId, r.Date)).ToList();
    }

    public virtual async Task<List<EmployeeRuleObservation>> GetLatestBeforeAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly before, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        if (ids.Count == 0) return new List<EmployeeRuleObservation>();
        return await (await GetQueryableAsync())
            .Where(o => ids.Contains(o.EmployeeId) && o.Date < before)
            .GroupBy(o => o.EmployeeId)
            .Select(g => g.OrderByDescending(o => o.Date).ThenByDescending(o => o.CreationTime).ThenByDescending(o => o.Id).First())
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeRuleObservation>> GetLatestSyncedPerDayAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        if (ids.Count == 0) return new List<EmployeeRuleObservation>();
        var latest = await (await GetQueryableAsync())
            .Where(o => ids.Contains(o.EmployeeId) && o.Date >= from && o.Date <= to)
            .GroupBy(o => new { o.EmployeeId, o.Date })
            .Select(g => g.OrderByDescending(o => o.CreationTime).ThenByDescending(o => o.Id).First())
            .ToListAsync(GetCancellationToken(cancellationToken));
        if (latest.Count == 0) return latest;

        var batchIds = latest.Select(o => o.ImportBatchId).Distinct().ToList();
        var synced = (await (await GetDbContextAsync()).ImportBatches
            .Where(b => batchIds.Contains(b.Id) && b.Origin == ImportBatchOrigin.Sync)
            .Select(b => b.Id)
            .ToListAsync(GetCancellationToken(cancellationToken))).ToHashSet();
        return latest.Where(o => synced.Contains(o.ImportBatchId)).ToList();
    }

    public virtual async Task<List<Guid>> GetEmployeeIdsByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .Where(o => o.ImportBatchId == importBatchId)
            .Select(o => o.EmployeeId)
            .Distinct()
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<(DateOnly From, DateOnly To)?> GetDateRangeByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        var range = await query
            .Where(o => o.ImportBatchId == importBatchId)
            .GroupBy(o => 1)
            .Select(g => new { From = g.Min(o => o.Date), To = g.Max(o => o.Date) })
            .FirstOrDefaultAsync(GetCancellationToken(cancellationToken));
        return range == null ? null : (range.From, range.To);
    }

    public virtual async Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
    {
        var items = await (await GetQueryableAsync()).Where(o => o.ImportBatchId == importBatchId).ToListAsync(GetCancellationToken(cancellationToken));
        await DeleteManyAsync(items, autoSave: true, cancellationToken: cancellationToken);
    }
}
