using System;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Policy;

public class EfCoreStatutoryHolidayYearRepository
    : EfCoreRepository<IAttendanceDbContext, StatutoryHolidayYear, Guid>, IStatutoryHolidayYearRepository
{
    public EfCoreStatutoryHolidayYearRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider)
        : base(dbContextProvider) { }

    public virtual async Task<StatutoryHolidayYear?> FindAsync(int year, string region, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .FirstOrDefaultAsync(x => x.Year == year && x.Region == region, GetCancellationToken(cancellationToken));
}
