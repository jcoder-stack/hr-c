using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Sync;

public interface IWeComMemberPresenceRepository : IBasicRepository<WeComMemberPresence, Guid>
{
    Task<List<WeComMemberPresence>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>最早的第一次出现时间，即企微同步开始的时刻；还没有任何在册记录时为 null。</summary>
    Task<DateTime?> GetEarliestFirstSeenAsync(CancellationToken cancellationToken = default);

    Task<List<WeComMemberPresence>> GetByAccountsAsync(IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default);
}
