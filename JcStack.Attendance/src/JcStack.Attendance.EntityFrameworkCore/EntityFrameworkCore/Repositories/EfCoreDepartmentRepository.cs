using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Directory;

public class EfCoreDepartmentRepository : EfCoreRepository<IAttendanceDbContext, Department, Guid>, IDepartmentRepository
{
    public EfCoreDepartmentRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<Department>> GetListByKeywordAsync(string? filter, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .WhereIf(!string.IsNullOrWhiteSpace(filter), d => d.Name.Contains(filter!) || (d.Code != null && d.Code.Contains(filter!)))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<int> GetChildCountAsync(Guid parentId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).CountAsync(d => d.ParentId == parentId, GetCancellationToken(cancellationToken));

    public virtual async Task<List<Guid>> GetDescendantIdsAsync(Guid rootId, CancellationToken cancellationToken = default)
    {
        // 部门树规模小（数百），一次取全量在内存展开，避免递归 SQL 的方言差异。
        var all = await (await GetQueryableAsync()).Select(d => new { d.Id, d.ParentId }).ToListAsync(GetCancellationToken(cancellationToken));
        var result = new List<Guid> { rootId };
        var frontier = new Queue<Guid>();
        frontier.Enqueue(rootId);
        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            foreach (var child in all.Where(d => d.ParentId == current))
            {
                if (result.Contains(child.Id)) continue;
                result.Add(child.Id);
                frontier.Enqueue(child.Id);
            }
        }
        return result;
    }
}
