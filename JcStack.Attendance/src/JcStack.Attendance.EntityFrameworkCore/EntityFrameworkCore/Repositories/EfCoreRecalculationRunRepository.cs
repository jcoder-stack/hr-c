using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Calculation;

// FailedItems 由重算作业直接写库、不经聚合，不能用 EfCoreAggregateRepository 按集合对账：脱离跟踪的更新会把作业写入的行当成已移走删掉
public class EfCoreRecalculationRunRepository : EfCoreRepository<IAttendanceDbContext, RecalculationRun, Guid>, IRecalculationRunRepository
{
    public EfCoreRecalculationRunRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public override async Task<IQueryable<RecalculationRun>> WithDetailsAsync() => (await GetQueryableAsync()).Include(x => x.FailedItems);

    public virtual async Task<List<RecalculationRun>> GetActiveOverlappingAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => (x.Status == RecalculationRunStatus.Queued || x.Status == RecalculationRunStatus.Running) && x.DateFrom <= to && x.DateTo >= from)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<RecalculationRun>> GetPagedListAsync(int skipCount, int maxResultCount, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).OrderByDescending(x => x.CreationTime).Skip(skipCount).Take(maxResultCount).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetRunCountAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).LongCountAsync(GetCancellationToken(cancellationToken));

    public virtual async Task AddProgressAsync(Guid runId, int succeeded, int failed, int skipped, IReadOnlyList<RecalculationFailedItem> items, CancellationToken cancellationToken = default)
    {
        var ct = GetCancellationToken(cancellationToken);
        var db = await GetDbContextAsync();
        // 多个员工作业并发更新同一 Run，用 SQL 端累加避免乐观并发冲突
        await db.Set<RecalculationRun>().Where(x => x.Id == runId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Succeeded, x => x.Succeeded + succeeded)
            .SetProperty(x => x.Failed, x => x.Failed + failed)
            .SetProperty(x => x.Skipped, x => x.Skipped + skipped), ct);
        if (items.Count > 0)
        {
            await db.Set<RecalculationFailedItem>().AddRangeAsync(items, ct);
            await db.SaveChangesAsync(ct);
        }
    }

    public virtual async Task<bool> TryMarkEmployeeStartedAsync(Guid runId, Guid employeeId, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var ct = GetCancellationToken(cancellationToken);
        var db = await GetDbContextAsync();
        if (await db.Set<RecalculationRunEmployee>().AnyAsync(x => x.RunId == runId && x.EmployeeId == employeeId, ct))
            return false;
        await db.Set<RecalculationRunEmployee>().AddAsync(new RecalculationRunEmployee(GuidGenerator.Create(), CurrentTenant.Id, runId, employeeId, nowUtc), ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public virtual async Task<bool> TryMarkRunningAsync(Guid runId, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var db = await GetDbContextAsync();
        var affected = await db.Set<RecalculationRun>().Where(x => x.Id == runId && x.Status == RecalculationRunStatus.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, RecalculationRunStatus.Running).SetProperty(x => x.StartedAtUtc, nowUtc), GetCancellationToken(cancellationToken));
        return affected > 0;
    }

    public virtual async Task<bool> TryCompleteAsync(Guid runId, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var db = await GetDbContextAsync();
        var affected = await db.Set<RecalculationRun>()
            .Where(x => x.Id == runId && x.Status == RecalculationRunStatus.Running && x.Succeeded + x.Failed + x.Skipped >= x.TotalDays)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, x => x.Failed > 0 ? RecalculationRunStatus.CompletedWithErrors : RecalculationRunStatus.Completed)
                .SetProperty(x => x.CompletedAtUtc, nowUtc), GetCancellationToken(cancellationToken));
        return affected > 0;
    }

    public virtual async Task<bool> TryAbandonAsync(Guid runId, string reason, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var db = await GetDbContextAsync();
        var ct = GetCancellationToken(cancellationToken);
        var affected = await db.Set<RecalculationRun>().Where(x => x.Id == runId && (x.Status == RecalculationRunStatus.Queued || x.Status == RecalculationRunStatus.Running))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, RecalculationRunStatus.Abandoned).SetProperty(x => x.AbandonReason, reason).SetProperty(x => x.AbandonedAtUtc, nowUtc), ct);
        // ExecuteUpdateAsync 绕过变更跟踪，若同一 UoW 里已加载过该实体，需刷新使其反映数据库最新状态
        if (affected > 0)
        {
            var tracked = db.ChangeTracker.Entries<RecalculationRun>().FirstOrDefault(e => e.Entity.Id == runId);
            if (tracked != null)
                await tracked.ReloadAsync(ct);
        }
        return affected > 0;
    }

    public virtual async Task<RecalculationRunStatus?> FindStatusAsync(Guid runId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.Id == runId).Select(x => (RecalculationRunStatus?)x.Status).FirstOrDefaultAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<RecalculationRun?> GetLatestOverlappingAsync(DateOnly from, DateOnly to, bool includeEmployeeSync = true, CancellationToken cancellationToken = default)
        => await (await WithDetailsAsync()).Where(x => x.DateFrom <= to && x.DateTo >= from).WhereIf(!includeEmployeeSync, x => !x.FromEmployeeSync).OrderByDescending(x => x.CreationTime).FirstOrDefaultAsync(GetCancellationToken(cancellationToken));
}
