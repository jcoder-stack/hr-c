using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using JcStack.Attendance.Periods;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class EfCoreAttendancePeriodRepository : EfCoreRepository<IAttendanceDbContext, AttendancePeriod, Guid>, IAttendancePeriodRepository
{
    public EfCoreAttendancePeriodRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<AttendancePeriod?> FindByCodeAsync(string code, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).FirstOrDefaultAsync(x => x.Code == code, GetCancellationToken(cancellationToken));

    public virtual async Task<List<AttendancePeriod>> GetListAsync(DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        return await query
            .WhereIf(from.HasValue, x => x.DateTo >= from!.Value)
            .WhereIf(to.HasValue, x => x.DateFrom <= to!.Value)
            .OrderBy(x => x.DateFrom)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<ClosedRange>> GetClosedRangesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var query = await GetQueryableAsync();
        var rows = await query
            .Where(x => x.Status == PeriodStatus.Closed && x.DateFrom <= to && x.DateTo >= from)
            .Select(x => new { x.DateFrom, x.DateTo, x.Code, x.ClosedAtUtc })
            .ToListAsync(GetCancellationToken(cancellationToken));
        return rows.Select(x => new ClosedRange(x.DateFrom, x.DateTo, x.Code, x.ClosedAtUtc)).ToList();
    }

    public virtual async Task<AttendancePeriod?> GetContainingAsync(DateOnly date, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).FirstOrDefaultAsync(x => x.DateFrom <= date && x.DateTo >= date, GetCancellationToken(cancellationToken));
}
