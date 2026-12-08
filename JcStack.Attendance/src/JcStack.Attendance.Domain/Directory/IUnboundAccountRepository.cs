using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Directory;

public interface IUnboundAccountRepository : IBasicRepository<UnboundAccount, Guid>
{
    Task<UnboundAccount?> FindByAccountAsync(string account, CancellationToken cancellationToken = default);

    Task<List<UnboundAccount>> GetListByAccountsAsync(IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default);

    /// <summary>列表页取一页；<paramref name="status"/> 为空取全部状态。</summary>
    Task<List<UnboundAccount>> GetPagedListAsync(UnboundAccountStatus? status, string? filter, int skip, int take, CancellationToken cancellationToken = default);

    Task<long> GetCountAsync(UnboundAccountStatus? status, string? filter, CancellationToken cancellationToken = default);
}
