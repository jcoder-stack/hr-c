using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.OvertimeMachine;

public class EfCoreOvertimeMachinePunchRepository : EfCoreRepository<IAttendanceDbContext, OvertimeMachinePunch, Guid>, IOvertimeMachinePunchRepository
{
    public EfCoreOvertimeMachinePunchRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<OvertimeMachinePunch>> GetListAsync(IReadOnlyCollection<Guid> personIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = personIds.ToList();
        return await (await GetQueryableAsync())
            .Where(x => ids.Contains(x.PersonId) && x.Date >= from && x.Date <= to)
            .OrderBy(x => x.PersonId).ThenBy(x => x.Date).ThenBy(x => x.MinuteOfDay)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<OvertimeMachineCardStats>> GetStatsAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .GroupBy(x => x.PersonId)
            .Select(g => new OvertimeMachineCardStats(g.Key, g.Count(), g.Min(x => x.Date), g.Max(x => x.Date)))
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<DateOnly?> GetLastDateAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).MaxAsync(x => (DateOnly?)x.Date, GetCancellationToken(cancellationToken));

    public virtual async Task DeleteByBatchAsync(Guid batchId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.ImportBatchId == batchId).ExecuteDeleteAsync(GetCancellationToken(cancellationToken));
}
