using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Settlement;

public interface IReconcileSnapshotRepository : IBasicRepository<ReconcileSnapshot, Guid>
{
    /// <summary>没有导入批次的那一行（企微月报、对账页整体上传的旧文员表）。</summary>
    Task<ReconcileSnapshot?> FindAsync(string periodCode, ReconcileSnapshotKind kind, CancellationToken cancellationToken = default);
    Task<List<ReconcileSnapshot>> GetListAsync(string periodCode, ReconcileSnapshotKind kind, CancellationToken cancellationToken = default);
    Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
}
