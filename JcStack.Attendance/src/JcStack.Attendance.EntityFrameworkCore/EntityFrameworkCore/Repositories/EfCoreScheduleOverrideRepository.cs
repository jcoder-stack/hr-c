using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Periods;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class EfCoreScheduleOverrideRepository : EfCoreRepository<IAttendanceDbContext, ScheduleOverride, Guid>, IScheduleOverrideRepository
{
    private static readonly string[] SortFields = { nameof(ScheduleOverride.Date), nameof(ScheduleOverride.Scope), nameof(ScheduleOverride.TargetId), nameof(ScheduleOverride.Kind), nameof(ScheduleOverride.CreationTime) };

    public EfCoreScheduleOverrideRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<ScheduleOverride?> FindAsync(ScheduleOverrideScope scope, Guid targetId, DateOnly date, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.FirstOrDefaultAsync(x => x.Scope == scope && x.TargetId == targetId && x.Date == date, GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<ScheduleOverride>> GetListInRangeAsync(IReadOnlyCollection<Guid> targetIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = targetIds.ToList();
        var query = await GetQueryableAsync();
        return await query
            .Where(x => ids.Contains(x.TargetId) && x.Date >= from && x.Date <= to)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<ScheduleOverride>> GetListByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.Where(x => x.ImportBatchId == importBatchId).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
        => await DeleteManyAsync(await GetListByBatchAsync(importBatchId, cancellationToken), cancellationToken: cancellationToken);

    public virtual async Task<List<ScheduleOverride>> GetPagedListAsync(ScheduleOverrideScope? scope, Guid? targetId, DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? keywordEmployeeIds, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await ApplyFilter(query, scope, targetId, from, to, keywordEmployeeIds)
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, nameof(ScheduleOverride.Date)))
            .ThenBy(x => x.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<long> GetCountAsync(ScheduleOverrideScope? scope, Guid? targetId, DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? keywordEmployeeIds, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), scope, targetId, from, to, keywordEmployeeIds).LongCountAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<ScheduleOverride> ApplyFilter(IQueryable<ScheduleOverride> query, ScheduleOverrideScope? scope, Guid? targetId, DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? keywordEmployeeIds)
    {
        var keywordIds = keywordEmployeeIds?.ToList();
        return query
            .Where(x => x.Date >= from && x.Date <= to)
            // 关键字来自员工姓名 / 工号，只有员工范围的覆盖才可能命中
            .WhereIf(keywordIds != null, x => x.Scope == ScheduleOverrideScope.Employee && keywordIds!.Contains(x.TargetId))
            .WhereIf(scope.HasValue, x => x.Scope == scope)
            .WhereIf(targetId.HasValue, x => x.TargetId == targetId);
    }

    public virtual async Task<int> CountByShiftAsync(Guid shiftId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default)
    {
        var query = (await GetQueryableAsync()).Where(x => x.ShiftId == shiftId);
        foreach (var range in excluding)
            query = query.Where(x => x.Date < range.From || x.Date > range.To);
        return await query.CountAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<int> CountByGroupAsync(Guid groupId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default)
    {
        var query = (await GetQueryableAsync()).Where(x => x.Scope == ScheduleOverrideScope.AttendanceGroup && x.TargetId == groupId);
        foreach (var range in excluding)
            query = query.Where(x => x.Date < range.From || x.Date > range.To);
        return await query.CountAsync(GetCancellationToken(cancellationToken));
    }
}
