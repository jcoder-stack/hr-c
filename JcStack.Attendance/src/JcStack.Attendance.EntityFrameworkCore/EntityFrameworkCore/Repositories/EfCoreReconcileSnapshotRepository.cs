using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class EfCoreReconcileSnapshotRepository : EfCoreRepository<IAttendanceDbContext, ReconcileSnapshot, Guid>, IReconcileSnapshotRepository
{
    public EfCoreReconcileSnapshotRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<ReconcileSnapshot?> FindAsync(string periodCode, ReconcileSnapshotKind kind, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).FirstOrDefaultAsync(x => x.PeriodCode == periodCode && x.Kind == kind && x.ImportBatchId == null, GetCancellationToken(cancellationToken));

    public virtual async Task<List<ReconcileSnapshot>> GetListAsync(string periodCode, ReconcileSnapshotKind kind, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.PeriodCode == periodCode && x.Kind == kind).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
        => await DeleteAsync(x => x.ImportBatchId == importBatchId, cancellationToken: GetCancellationToken(cancellationToken));
}
