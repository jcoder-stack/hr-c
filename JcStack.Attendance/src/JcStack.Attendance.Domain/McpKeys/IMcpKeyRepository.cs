using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.McpKeys;

public interface IMcpKeyRepository : IBasicRepository<McpKey, Guid>
{
    Task<McpKey?> FindByHashAsync(string keyHash, CancellationToken cancellationToken = default);

    /// <summary>未撤销且未过期（<c>ExpiresAt</c> 为空或晚于 <paramref name="now"/>）的把数。</summary>
    Task<int> CountUsableAsync(Guid userId, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>同一用户未撤销的密钥里有没有这个名字；已撤销的名字可以再用。</summary>
    Task<bool> NameInUseAsync(Guid userId, string name, CancellationToken cancellationToken = default);

    Task<List<McpKey>> GetListByUserAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<List<McpKey>> GetPagedListAsync(Guid? userId, int skipCount, int maxResultCount, CancellationToken cancellationToken = default);

    Task<long> GetCountAsync(Guid? userId, CancellationToken cancellationToken = default);
}
