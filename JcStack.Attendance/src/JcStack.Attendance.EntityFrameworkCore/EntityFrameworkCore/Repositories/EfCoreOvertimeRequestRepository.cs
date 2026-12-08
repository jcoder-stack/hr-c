using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Request;

public class EfCoreOvertimeRequestRepository : EfCoreRepository<IAttendanceDbContext, OvertimeRequest, Guid>, IOvertimeRequestRepository
{
    public EfCoreOvertimeRequestRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<OvertimeRequest>> GetListAsync(IReadOnlyCollection<Guid>? employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds?.ToList();
        return await (await GetQueryableAsync())
            .Where(x => x.Date >= from && x.Date <= to)
            .WhereIf(ids != null, x => ids!.Contains(x.EmployeeId))
            .OrderBy(x => x.Date).ThenBy(x => x.EmployeeId)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<OvertimeRequest>> GetListByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.ImportBatchId == importBatchId).ToListAsync(GetCancellationToken(cancellationToken));
}
