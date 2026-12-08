using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Punch;

public interface IWeComRawPunchRowRepository : IBasicRepository<WeComRawPunchRow, Guid>
{
    /// <summary>按日期、行号排序。</summary>
    Task<List<WeComRawPunchRow>> GetListAsync(string weComAccount, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>一个月约三万行，走 EF 变更跟踪要一百秒、会顶到前端代理超时，所以直接批量 INSERT。</summary>
    Task InsertBulkAsync(IReadOnlyCollection<WeComRawPunchRow> rows, CancellationToken cancellationToken = default);
    Task DeleteRangeAsync(WeComRawSheet sheet, IReadOnlyCollection<string> weComAccounts, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
}
