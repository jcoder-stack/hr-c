using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Calculation;

public interface IRecalculationRunRepository : IBasicRepository<RecalculationRun, Guid>
{
    Task<List<RecalculationRun>> GetActiveOverlappingAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<List<RecalculationRun>> GetPagedListAsync(int skipCount, int maxResultCount, CancellationToken cancellationToken = default);
    Task<long> GetRunCountAsync(CancellationToken cancellationToken = default);
    Task AddProgressAsync(Guid runId, int succeeded, int failed, int skipped, IReadOnlyList<RecalculationFailedItem> items, CancellationToken cancellationToken = default);
    /// <summary>把 (RunId, EmployeeId) 标记为已处理；已存在返回 false，否则插入并返回 true，用于让重算作业的重试保持幂等。</summary>
    Task<bool> TryMarkEmployeeStartedAsync(Guid runId, Guid employeeId, DateTime nowUtc, CancellationToken cancellationToken = default);
    Task<bool> TryMarkRunningAsync(Guid runId, DateTime nowUtc, CancellationToken cancellationToken = default);
    Task<bool> TryCompleteAsync(Guid runId, DateTime nowUtc, CancellationToken cancellationToken = default);
    /// <summary>把处于 Queued/Running 的 Run 标记为 Abandoned；成功时会刷新同一 UoW 内已跟踪的实体，使其反映数据库最新状态。</summary>
    Task<bool> TryAbandonAsync(Guid runId, string reason, DateTime nowUtc, CancellationToken cancellationToken = default);
    /// <summary>只读 Run 当前状态、不加载聚合；Run 不存在时返回 null。</summary>
    Task<RecalculationRunStatus?> FindStatusAsync(Guid runId, CancellationToken cancellationToken = default);
    /// <param name="includeEmployeeSync">为 false 时不计入按人同步触发的重算；周期级提示（是否已重算）据此排除，它们只重算了一个人。</param>
    Task<RecalculationRun?> GetLatestOverlappingAsync(DateOnly from, DateOnly to, bool includeEmployeeSync = true, CancellationToken cancellationToken = default);
}
