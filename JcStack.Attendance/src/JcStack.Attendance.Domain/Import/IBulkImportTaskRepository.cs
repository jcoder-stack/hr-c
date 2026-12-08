using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Import;

public interface IBulkImportTaskRepository : IBasicRepository<BulkImportTask, Guid>
{
    /// <summary>当前租户未结束的任务（同一时间至多一个），含子集合。</summary>
    Task<BulkImportTask?> FindActiveAsync(CancellationToken cancellationToken = default);
    /// <summary>列表页一页，含子集合，新的在前。</summary>
    Task<List<BulkImportTask>> GetPagedListAsync(int skipCount, int maxResultCount, CancellationToken cancellationToken = default);
}
