using System;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Settlement;

public class EfCorePeriodInspectionRepository : EfCoreRepository<IAttendanceDbContext, PeriodInspection, Guid>, IPeriodInspectionRepository
{
    public EfCorePeriodInspectionRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<PeriodInspection?> FindByCodeAsync(string periodCode, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).FirstOrDefaultAsync(x => x.PeriodCode == periodCode, GetCancellationToken(cancellationToken));
}
