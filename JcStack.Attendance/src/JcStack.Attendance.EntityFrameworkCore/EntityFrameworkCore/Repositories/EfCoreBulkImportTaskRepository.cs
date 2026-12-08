using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Import;

public class EfCoreBulkImportTaskRepository : EfCoreAggregateRepository<BulkImportTask>, IBulkImportTaskRepository
{
    private static readonly BulkImportStatus[] Finished = { BulkImportStatus.Completed, BulkImportStatus.Stopped, BulkImportStatus.Discarded };

    public EfCoreBulkImportTaskRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public override async Task<IQueryable<BulkImportTask>> WithDetailsAsync()
        => (await GetQueryableAsync()).Include(x => x.Files).Include(x => x.Items).Include(x => x.Issues).Include(x => x.Periods).AsSplitQuery();

    public virtual async Task<BulkImportTask?> FindActiveAsync(CancellationToken cancellationToken = default)
        => await (await WithDetailsAsync())
            .Where(x => !Finished.Contains(x.Status))
            .OrderByDescending(x => x.CreationTime)
            .FirstOrDefaultAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<BulkImportTask>> GetPagedListAsync(int skipCount, int maxResultCount, CancellationToken cancellationToken = default)
        => await (await WithDetailsAsync())
            .OrderByDescending(x => x.CreationTime)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));
}
