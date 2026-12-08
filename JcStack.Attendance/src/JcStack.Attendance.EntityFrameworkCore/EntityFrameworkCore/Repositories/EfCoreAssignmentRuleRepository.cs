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

public class EfCoreAssignmentRuleRepository : EfCoreRepository<IAttendanceDbContext, AssignmentRule, Guid>, IAssignmentRuleRepository
{
    private static readonly string[] SortFields = { nameof(AssignmentRule.EffectiveDate), nameof(AssignmentRule.ExpiryDate), nameof(AssignmentRule.IncludeSubDepartments), nameof(AssignmentRule.CreationTime) };

    public EfCoreAssignmentRuleRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<AssignmentRule>> GetPagedListAsync(IReadOnlyCollection<Guid>? departmentIds, IReadOnlyCollection<Guid>? tagIds, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), departmentIds, tagIds)
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, nameof(AssignmentRule.EffectiveDate)))
            .ThenBy(r => r.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetCountAsync(IReadOnlyCollection<Guid>? departmentIds, IReadOnlyCollection<Guid>? tagIds, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), departmentIds, tagIds).LongCountAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<AssignmentRule> ApplyFilter(IQueryable<AssignmentRule> query, IReadOnlyCollection<Guid>? departmentIds, IReadOnlyCollection<Guid>? tagIds)
    {
        if (departmentIds == null && tagIds == null) return query;
        var deptIds = departmentIds?.ToList() ?? new List<Guid>();
        var tIds = tagIds?.ToList() ?? new List<Guid>();
        return query.Where(r => (r.DepartmentId != null && deptIds.Contains(r.DepartmentId.Value))
                             || (r.TagId != null && tIds.Contains(r.TagId.Value)));
    }

    public virtual async Task<List<AssignmentRule>> GetListByDepartmentIdsAsync(IReadOnlyCollection<Guid> departmentIds, CancellationToken cancellationToken = default)
    {
        var ids = departmentIds.ToList();
        var query = await GetQueryableAsync();
        return await query.Where(r => r.DepartmentId != null && ids.Contains(r.DepartmentId.Value)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<int> GetCountByDepartmentAsync(Guid departmentId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).CountAsync(r => r.DepartmentId == departmentId, GetCancellationToken(cancellationToken));

    public virtual async Task<List<AssignmentRule>> GetListByTagIdsAsync(IReadOnlyCollection<Guid> tagIds, CancellationToken cancellationToken = default)
    {
        if (tagIds.Count == 0) return new List<AssignmentRule>();
        var ids = tagIds.ToList();
        var query = await GetQueryableAsync();
        return await query.Where(r => r.TagId != null && ids.Contains(r.TagId.Value)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<AssignmentRule>> GetTagRulesAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(r => r.TagId != null).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<AssignmentRule>> GetDepartmentRulesAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(r => r.DepartmentId != null).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<AssignmentRule>> GetListWithBoundaryInAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        // 失效次日落在 [from, to] 等价于失效日落在 [from - 1, to - 1]，这样比较的是列本身，不必在 SQL 里做日期运算
        var expiryFrom = from.AddDays(-1);
        var expiryTo = to.AddDays(-1);
        return await (await GetQueryableAsync())
            .Where(r => (r.EffectiveDate >= from && r.EffectiveDate <= to)
                     || (r.ExpiryDate != null && r.ExpiryDate >= expiryFrom && r.ExpiryDate <= expiryTo))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<int> GetCountByTagAsync(Guid tagId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).CountAsync(r => r.TagId == tagId, GetCancellationToken(cancellationToken));

    public virtual async Task<int> GetCountByGroupInRangeAsync(Guid groupId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .Where(r => r.AttendanceGroupId == groupId && r.EffectiveDate <= to && (r.ExpiryDate == null || r.ExpiryDate >= from))
            .CountAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<int> CountByGroupAsync(Guid groupId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default)
    {
        var query = (await GetQueryableAsync()).Where(x => x.AttendanceGroupId == groupId);
        foreach (var range in excluding.MergeContiguous())
            query = query.Where(x => x.EffectiveDate < range.From || x.ExpiryDate == null || x.ExpiryDate > range.To);
        return await query.CountAsync(GetCancellationToken(cancellationToken));
    }
}
