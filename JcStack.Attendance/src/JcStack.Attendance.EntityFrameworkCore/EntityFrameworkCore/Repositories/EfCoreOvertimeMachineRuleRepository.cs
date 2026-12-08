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

public class EfCoreOvertimeMachineRuleRepository : EfCoreRepository<IAttendanceDbContext, OvertimeMachineRule, Guid>, IOvertimeMachineRuleRepository
{
    public EfCoreOvertimeMachineRuleRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<OvertimeMachineRule>> GetListAsync(CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .OrderBy(x => x.AttendanceGroupId).ThenBy(x => x.EffectiveFrom)
            .ToListAsync(GetCancellationToken(cancellationToken));
}
