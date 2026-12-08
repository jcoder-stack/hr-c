using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Sync;

public interface ISyncRunRepository : IBasicRepository<SyncRun, Guid>
{
    /// <summary>最近一次（按开始时间）符合条件的运行，含记录项；mode / statuses 为 null 表示不限。</summary>
    Task<SyncRun?> FindLatestAsync(SyncSource source, SyncMode? mode, SyncRunStatus[]? statuses, CancellationToken cancellationToken = default);

    /// <summary>在 <paramref name="beforeUtc"/> 之前就已结束的最近一次（按开始时间）符合条件的运行，不含记录项。</summary>
    Task<SyncRun?> FindLatestFinishedBeforeAsync(SyncSource source, SyncMode mode, SyncRunStatus[] statuses, DateTime beforeUtc, CancellationToken cancellationToken = default);

    /// <summary>列表页一页，新的在前，不含记录项。</summary>
    Task<List<SyncRun>> GetPagedListAsync(SyncSource? source, int skipCount, int maxResultCount, CancellationToken cancellationToken = default);

    /// <summary>状态仍为运行中的运行，不含记录项。</summary>
    Task<List<SyncRun>> GetRunningListAsync(SyncSource source, CancellationToken cancellationToken = default);

    /// <summary>排队中或运行中的运行，不含记录项。</summary>
    Task<List<SyncRun>> GetActiveListAsync(SyncSource source, CancellationToken cancellationToken = default);

    /// <summary>该周期最近一次（按开始时间）的运行，含记录项。</summary>
    Task<SyncRun?> FindLatestForPeriodAsync(string periodCode, CancellationToken cancellationToken = default);

    /// <summary>该周期最近一次（按开始时间）成功或部分成功的运行，不含记录项。</summary>
    Task<SyncRun?> FindLatestSucceededForPeriodAsync(string periodCode, CancellationToken cancellationToken = default);

    /// <summary>该周期是否有过成功或部分成功的运行。</summary>
    Task<bool> AnySucceededForPeriodAsync(string periodCode, CancellationToken cancellationToken = default);

    /// <summary>该周期在 <paramref name="sinceUtc"/> 之后定时触发的运行（不论成败），不含记录项；按创建时间看，排队的运行开跑后开始时间会被改写。</summary>
    Task<List<SyncRun>> GetScheduledForPeriodSinceAsync(string periodCode, DateTime sinceUtc, CancellationToken cancellationToken = default);

    Task<long> GetCountAsync(SyncSource? source, CancellationToken cancellationToken = default);

    /// <summary>以往任意运行里已经记过的这一类记录项的外部键，用于「同一个键只记一次」。</summary>
    Task<HashSet<string>> GetExistingItemKeysAsync(SyncRunItemType type, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default);
}
