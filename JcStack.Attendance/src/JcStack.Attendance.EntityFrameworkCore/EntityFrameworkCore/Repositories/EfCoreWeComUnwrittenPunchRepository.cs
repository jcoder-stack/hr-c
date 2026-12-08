using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Sync;

public class EfCoreWeComUnwrittenPunchRepository : EfCoreRepository<IAttendanceDbContext, WeComUnwrittenPunch, Guid>, IWeComUnwrittenPunchRepository
{
    public EfCoreWeComUnwrittenPunchRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<WeComUnwrittenPunch>> GetListAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        if (employeeIds.Count == 0) return new List<WeComUnwrittenPunch>();
        return await (await GetQueryableAsync())
            .Where(p => employeeIds.Contains(p.EmployeeId) && p.Date >= from && p.Date <= to)
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task ReplaceAsync(IReadOnlyCollection<Guid> employeeIds, IReadOnlyCollection<DateOnly> dates, DateTime fromUtc, IReadOnlyCollection<WeComUnwrittenPunch> punches, CancellationToken cancellationToken = default)
    {
        cancellationToken = GetCancellationToken(cancellationToken);
        if (employeeIds.Count > 0 && dates.Count > 0)
        {
            var old = await (await GetQueryableAsync())
                .Where(p => employeeIds.Contains(p.EmployeeId) && dates.Contains(p.Date) && p.PunchTimeUtc >= fromUtc)
                .ToListAsync(cancellationToken);
            // 先落库删除，否则同键新行在同一次提交里会撞唯一索引
            await DeleteManyAsync(old, autoSave: true, cancellationToken: cancellationToken);
        }
        if (punches.Count > 0) await InsertManyAsync(punches, autoSave: true, cancellationToken: cancellationToken);
    }
}
