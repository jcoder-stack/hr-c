using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Import;

public interface IPendingAccountRowRepository : IBasicRepository<PendingAccountRow, Guid>
{
    Task<List<PendingAccountRow>> GetListByAccountAsync(string account, CancellationToken cancellationToken = default);

    /// <summary>这些账号各自暂存了多少行，账号没有暂存行时不出现在结果里；概况快照不计入，见 <see cref="PendingRowCodec.IsCountedRow"/>。</summary>
    Task<Dictionary<string, int>> CountByAccountsAsync(IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default);

    /// <summary>暂存在这些批次上的不重复账号数与行数（行数口径同 <see cref="PendingRowCodec.IsCountedRow(ImportKind, string, DateOnly?)"/>）。</summary>
    Task<(int Accounts, int Rows)> CountByBatchesAsync(IReadOnlyCollection<Guid> batchIds, CancellationToken cancellationToken = default);

    /// <summary>删除立即落库：调用方紧接着要重放这些行。</summary>
    Task DeleteByAccountAsync(string account, CancellationToken cancellationToken = default);

    /// <summary>这些账号已暂存的同类行，用于重导时按去重键识别哪些行已经暂存过、哪些行本次已经入库。</summary>
    Task<List<PendingAccountRow>> GetListByAccountsAsync(ImportKind kind, IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default);

    Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);

    /// <summary>这些账号的暂存行按（账号、原批次、种类）分组计数：待绑定列表据此说清一个账号涉及哪几个批次；行数不计概况快照，见 <see cref="PendingRowCodec.IsCountedRow"/>。</summary>
    Task<List<PendingRowBatchGroup>> GetBatchGroupsByAccountsAsync(IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default);

    /// <summary>数据日期落在区间内的账号，各自的行数与首末日期；没有数据日期的行（花名册、标签类）不计。首末日期覆盖该账号所有暂存行，行数不计概况快照，见 <see cref="PendingRowCodec.IsCountedRow"/>。</summary>
    Task<List<PendingAccountRange>> GetAccountsInRangeAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}

public sealed record PendingRowBatchGroup(string Account, Guid ImportBatchId, ImportKind Kind, int RowCount);

public sealed record PendingAccountRange(string Account, int RowCount, DateOnly FirstDate, DateOnly LastDate);
