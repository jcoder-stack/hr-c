using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Directory;

public interface IDepartmentRepository : IBasicRepository<Department, Guid>
{
    /// <summary>按关键字（名称或编码）取部门，关键字为空时返回全部。</summary>
    Task<List<Department>> GetListByKeywordAsync(string? filter, CancellationToken cancellationToken = default);

    /// <summary>返回 rootId 及其全部后代部门 Id（含自身）。</summary>
    Task<List<Guid>> GetDescendantIdsAsync(Guid rootId, CancellationToken cancellationToken = default);

    /// <summary>直接挂在 parentId 下的子部门数。</summary>
    Task<int> GetChildCountAsync(Guid parentId, CancellationToken cancellationToken = default);
}
