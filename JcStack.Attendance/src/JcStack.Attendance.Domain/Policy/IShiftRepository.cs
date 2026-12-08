using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Policy;

public interface IShiftRepository : IBasicRepository<Shift, Guid>
{
    Task<Shift?> FindByCodeAsync(string code, bool includeDetails = true, CancellationToken cancellationToken = default);
    Task<List<Shift>> GetListByIdsAsync(IReadOnlyCollection<Guid> ids, bool includeDetails = false, CancellationToken cancellationToken = default);
    Task<List<Shift>> GetPagedListAsync(string? filter, int skipCount, int maxResultCount, string? sorting, bool includeDetails = false, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(string? filter, CancellationToken cancellationToken = default);
    /// <summary>当前租户全部班次的颜色序号，一个班次一项。</summary>
    Task<List<int>> GetColorIndexesAsync(CancellationToken cancellationToken = default);
}
