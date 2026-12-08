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

public class EfCoreEmployeeAssignmentRepository : EfCoreRepository<IAttendanceDbContext, EmployeeAssignment, Guid>, IEmployeeAssignmentRepository
{
    private static readonly string[] SortFields = { nameof(EmployeeAssignment.EffectiveDate), nameof(EmployeeAssignment.ExpiryDate), nameof(EmployeeAssignment.EmployeeId), nameof(EmployeeAssignment.AttendanceGroupId), nameof(EmployeeAssignment.Source), nameof(EmployeeAssignment.CreationTime) };

    public EfCoreEmployeeAssignmentRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<EmployeeAssignment>> GetListByEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.Where(a => a.EmployeeId == employeeId).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeAssignment>> GetListByEmployeesInRangeAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        var query = await GetQueryableAsync();
        return await query
            .Where(a => ids.Contains(a.EmployeeId) && a.EffectiveDate <= to && (a.ExpiryDate == null || a.ExpiryDate >= from))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeAssignment>> GetListByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.Where(a => a.ImportBatchId == importBatchId).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
        => await DeleteManyAsync(await GetListByBatchAsync(importBatchId, cancellationToken), cancellationToken: cancellationToken);

    public virtual async Task<List<EmployeeAssignment>> GetListByGroupInRangeAsync(Guid groupId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .Where(a => a.AttendanceGroupId == groupId && a.EffectiveDate <= to && (a.ExpiryDate == null || a.ExpiryDate >= from))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Guid>> GetEmployeeIdsByGroupInRangeAsync(Guid groupId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .Where(a => a.AttendanceGroupId == groupId && a.EffectiveDate <= to && (a.ExpiryDate == null || a.ExpiryDate >= from))
            .Select(a => a.EmployeeId)
            .Distinct()
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeAssignment>> GetListByGroupAsync(Guid groupId, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.Where(a => a.AttendanceGroupId == groupId).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Guid>> GetEmployeeIdsActiveInRangeAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds?.ToList();
        var query = await GetQueryableAsync();
        return await query
            .Where(a => a.EffectiveDate <= to && (a.ExpiryDate == null || a.ExpiryDate >= from))
            .WhereIf(ids != null, a => ids!.Contains(a.EmployeeId))
            .Select(a => a.EmployeeId)
            .Distinct()
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeAssignment>> GetListByRuleAsync(Guid ruleId, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.Where(a => a.RuleId == ruleId).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<EmployeeAssignment>> GetPagedListAsync(Guid? employeeId, Guid? groupId, DateOnly? activeOn, IReadOnlyCollection<Guid>? keywordEmployeeIds, AssignmentSource? source, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await ApplyFilter(query, employeeId, groupId, activeOn, keywordEmployeeIds, source)
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, $"{nameof(EmployeeAssignment.EffectiveDate)} desc"))
            .ThenBy(x => x.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<long> GetCountAsync(Guid? employeeId, Guid? groupId, DateOnly? activeOn, IReadOnlyCollection<Guid>? keywordEmployeeIds, AssignmentSource? source, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), employeeId, groupId, activeOn, keywordEmployeeIds, source).LongCountAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<EmployeeAssignment> ApplyFilter(IQueryable<EmployeeAssignment> query, Guid? employeeId, Guid? groupId, DateOnly? activeOn, IReadOnlyCollection<Guid>? keywordEmployeeIds, AssignmentSource? source)
    {
        var keywordIds = keywordEmployeeIds?.ToList();
        return query
            .WhereIf(keywordIds != null, a => keywordIds!.Contains(a.EmployeeId))
            .WhereIf(employeeId.HasValue, a => a.EmployeeId == employeeId)
            .WhereIf(groupId.HasValue, a => a.AttendanceGroupId == groupId)
            .WhereIf(activeOn.HasValue, a => a.EffectiveDate <= activeOn!.Value && (a.ExpiryDate == null || a.ExpiryDate >= activeOn!.Value))
            .WhereIf(source.HasValue, a => a.Source == source!.Value);
    }

    public virtual async Task<int> CountByGroupAsync(Guid groupId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default)
    {
        var query = (await GetQueryableAsync()).Where(x => x.AttendanceGroupId == groupId);
        foreach (var range in excluding.MergeContiguous())
            query = query.Where(x => x.EffectiveDate < range.From || x.ExpiryDate == null || x.ExpiryDate > range.To);
        return await query.CountAsync(GetCancellationToken(cancellationToken));
    }
}
