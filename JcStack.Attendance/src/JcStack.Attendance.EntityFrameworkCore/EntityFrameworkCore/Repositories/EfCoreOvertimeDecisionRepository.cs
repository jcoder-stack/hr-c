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

public class EfCoreOvertimeDecisionRepository : EfCoreRepository<IAttendanceDbContext, OvertimeDecision, Guid>, IOvertimeDecisionRepository
{
    public EfCoreOvertimeDecisionRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<OvertimeDecision>> GetListAsync(IReadOnlyCollection<Guid>? employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds?.ToList();
        return await (await GetQueryableAsync())
            .Where(x => x.Date >= from && x.Date <= to)
            .WhereIf(ids != null, x => ids!.Contains(x.EmployeeId))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }
}
