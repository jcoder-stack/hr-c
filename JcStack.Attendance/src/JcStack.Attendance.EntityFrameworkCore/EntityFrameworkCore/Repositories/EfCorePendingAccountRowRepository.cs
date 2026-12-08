using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class EfCorePendingAccountRowRepository : EfCoreRepository<IAttendanceDbContext, PendingAccountRow, Guid>, IPendingAccountRowRepository
{
    public EfCorePendingAccountRowRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<PendingAccountRow>> GetListByAccountAsync(string account, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.Where(r => r.Account == account).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<Dictionary<string, int>> CountByAccountsAsync(IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        if (accounts.Count == 0) return new Dictionary<string, int>();
        var query = await GetQueryableAsync();
        // 是否计入概况快照要解析 Payload，SQL 里翻译不了，先取回账号/种类/载荷再在内存里过滤计数
        var rows = await query
            .Where(r => accounts.Contains(r.Account))
            .Select(r => new { r.Account, r.Kind, r.Payload })
            .ToListAsync(GetCancellationToken(cancellationToken));
        var rosterStart = await RosterStartAsync(cancellationToken);
        return rows
            .GroupBy(r => r.Account)
            .ToDictionary(g => g.Key, g => g.Count(r => PendingRowCodec.IsCountedRow(r.Kind, r.Payload, rosterStart)));
    }

    public virtual async Task<(int Accounts, int Rows)> CountByBatchesAsync(IReadOnlyCollection<Guid> batchIds, CancellationToken cancellationToken = default)
    {
        if (batchIds.Count == 0) return (0, 0);
        var query = await GetQueryableAsync();
        var rows = await query
            .Where(r => batchIds.Contains(r.ImportBatchId))
            .Select(r => new { r.Account, r.Kind, r.Payload })
            .ToListAsync(GetCancellationToken(cancellationToken));
        var rosterStart = await RosterStartAsync(cancellationToken);
        var counted = rows.Where(r => PendingRowCodec.IsCountedRow(r.Kind, r.Payload, rosterStart)).ToList();
        return (counted.Select(r => r.Account).Distinct().Count(), counted.Count);
    }

    public virtual async Task DeleteByAccountAsync(string account, CancellationToken cancellationToken = default)
    {
        var items = await (await GetQueryableAsync()).Where(r => r.Account == account).ToListAsync(GetCancellationToken(cancellationToken));
        await DeleteManyAsync(items, autoSave: true, cancellationToken: cancellationToken);
    }

    public virtual async Task<List<PendingAccountRow>> GetListByAccountsAsync(ImportKind kind, IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        if (accounts.Count == 0) return new List<PendingAccountRow>();
        var query = await GetQueryableAsync();
        return await query.Where(r => r.Kind == kind && accounts.Contains(r.Account)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
    {
        var items = await (await GetQueryableAsync()).Where(r => r.ImportBatchId == importBatchId).ToListAsync(GetCancellationToken(cancellationToken));
        await DeleteManyAsync(items, autoSave: true, cancellationToken: cancellationToken);
    }

    public virtual async Task<List<PendingRowBatchGroup>> GetBatchGroupsByAccountsAsync(IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        if (accounts.Count == 0) return new List<PendingRowBatchGroup>();
        var query = await GetQueryableAsync();
        var rows = await query
            .Where(r => accounts.Contains(r.Account))
            .Select(r => new { r.Account, r.ImportBatchId, r.Kind, r.Payload })
            .ToListAsync(GetCancellationToken(cancellationToken));
        var rosterStart = await RosterStartAsync(cancellationToken);
        return rows
            .GroupBy(r => new { r.Account, r.ImportBatchId, r.Kind })
            .Select(g => new PendingRowBatchGroup(g.Key.Account, g.Key.ImportBatchId, g.Key.Kind,
                g.Count(r => PendingRowCodec.IsCountedRow(r.Kind, r.Payload, rosterStart))))
            .ToList();
    }

    public virtual async Task<List<PendingAccountRange>> GetAccountsInRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        // SQLite 下 record 构造函数翻译不了，先投影匿名类型再在内存里组装；行数是否计入概况快照同理只能在内存里判断
        var rows = await query
            .Where(r => r.DataDate != null && r.DataDate >= from && r.DataDate <= to)
            .Select(r => new { r.Account, r.Kind, r.Payload, DataDate = r.DataDate!.Value })
            .ToListAsync(GetCancellationToken(cancellationToken));
        var rosterStart = await RosterStartAsync(cancellationToken);
        return rows
            .GroupBy(r => r.Account)
            .Select(g => new PendingAccountRange(g.Key, g.Count(r => PendingRowCodec.IsCountedRow(r.Kind, r.Payload, rosterStart)),
                g.Min(x => x.DataDate), g.Max(x => x.DataDate)))
            .ToList();
    }

    private async Task<DateOnly?> RosterStartAsync(CancellationToken cancellationToken)
        => await (await GetDbContextAsync()).Set<ImportBatch>()
            .Where(b => b.Kind == ImportKind.HrRoster && !b.DryRun && b.Status == ImportBatchStatus.Imported)
            .MinAsync(b => b.DataFrom, GetCancellationToken(cancellationToken));
}
