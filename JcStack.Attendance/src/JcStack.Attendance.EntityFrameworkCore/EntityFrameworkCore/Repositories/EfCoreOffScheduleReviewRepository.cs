using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Schedule;

public class EfCoreOffScheduleReviewRepository : EfCoreRepository<IAttendanceDbContext, OffScheduleReview, Guid>, IOffScheduleReviewRepository
{
    public EfCoreOffScheduleReviewRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<OffScheduleReview>> GetListAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default)
    {
        var query = (await GetQueryableAsync()).Where(x => x.Date >= from && x.Date <= to);
        if (employeeIds is not null)
        {
            var ids = employeeIds.ToList();
            query = query.Where(x => ids.Contains(x.EmployeeId));
        }
        return await query.OrderBy(x => x.Date).ThenBy(x => x.EmployeeId).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<OffScheduleReview>> GetListAsync(Guid employeeId, DateOnly date, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query.Where(x => x.EmployeeId == employeeId && x.Date == date).ToListAsync(GetCancellationToken(cancellationToken));
    }
}
