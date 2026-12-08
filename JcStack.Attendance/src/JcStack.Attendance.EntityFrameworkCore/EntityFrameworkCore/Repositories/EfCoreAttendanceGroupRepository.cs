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

namespace JcStack.Attendance.Policy;

public class EfCoreAttendanceGroupRepository : EfCoreRepository<IAttendanceDbContext, AttendanceGroup, Guid>, IAttendanceGroupRepository
{
    private static readonly string[] SortFields = { nameof(AttendanceGroup.Code), nameof(AttendanceGroup.Name), nameof(AttendanceGroup.IsActive), nameof(AttendanceGroup.CreationTime) };

    public EfCoreAttendanceGroupRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<AttendanceGroup?> FindByCodeAsync(string code, bool includeDetails = true, CancellationToken cancellationToken = default)
    {
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.FirstOrDefaultAsync(x => x.Code == code, GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<AttendanceGroup>> GetListByIdsAsync(IReadOnlyCollection<Guid> ids, bool includeDetails = false, CancellationToken cancellationToken = default)
    {
        var idList = ids.ToList();
        var query = includeDetails ? await WithDetailsAsync() : await GetQueryableAsync();
        return await query.Where(x => idList.Contains(x.Id)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<AttendanceGroup>> GetActiveListAsync(CancellationToken cancellationToken = default)
    {
        var query = await WithDetailsAsync();
        return await query.Where(x => x.IsActive).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<AttendanceGroup>> GetListReferencingShiftAsync(Guid shiftId, CancellationToken cancellationToken = default)
    {
        // 循环 / 轮换序列存成一列序列化文本，SQL 里没法按元素匹配；考勤组只有个位到两位数，全取回来在内存里判断
        var groups = await (await GetQueryableAsync()).ToListAsync(GetCancellationToken(cancellationToken));
        return groups.Where(g => g.ReferencedShiftIds.Contains(shiftId)).ToList();
    }

    public virtual async Task<List<AttendanceGroup>> GetPagedListAsync(string? filter, bool? isActive, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default)
    {
        var query = await WithDetailsAsync();
        return await ApplyFilter(query, filter, isActive)
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, nameof(AttendanceGroup.Code)))
            .ThenBy(x => x.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<long> GetCountAsync(string? filter, bool? isActive, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), filter, isActive).LongCountAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<AttendanceGroup> ApplyFilter(IQueryable<AttendanceGroup> query, string? filter, bool? isActive)
        => query.WhereIf(!string.IsNullOrWhiteSpace(filter), x => x.Code.Contains(filter!) || x.Name.Contains(filter!))
            .WhereIf(isActive.HasValue, x => x.IsActive == isActive!.Value);
}
