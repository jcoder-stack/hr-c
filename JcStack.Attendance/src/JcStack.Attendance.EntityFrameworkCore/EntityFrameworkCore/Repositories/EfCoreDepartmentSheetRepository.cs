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

public class EfCoreDepartmentSheetRepository : EfCoreRepository<IAttendanceDbContext, DepartmentSheet, Guid>, IDepartmentSheetRepository
{
    public EfCoreDepartmentSheetRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<DepartmentSheet>> GetOrderedListAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<DepartmentSheet?> FindByNameAsync(string name, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).FirstOrDefaultAsync(x => x.Name == name, GetCancellationToken(cancellationToken));
}

public class EfCoreDepartmentSheetSourceRepository : EfCoreRepository<IAttendanceDbContext, DepartmentSheetSource, Guid>, IDepartmentSheetSourceRepository
{
    public EfCoreDepartmentSheetSourceRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<DepartmentSheetSource>> GetListUpToAsync(string periodCode, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.PeriodCode.CompareTo(periodCode) <= 0).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<DepartmentSheetSource>> GetListByPeriodAsync(string periodCode, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.PeriodCode == periodCode).ToListAsync(GetCancellationToken(cancellationToken));
}
