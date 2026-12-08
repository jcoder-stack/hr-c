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

public class EfCoreOvertimeMachinePersonRepository : EfCoreRepository<IAttendanceDbContext, OvertimeMachinePerson, Guid>, IOvertimeMachinePersonRepository
{
    public EfCoreOvertimeMachinePersonRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<OvertimeMachinePerson>> GetListAsync(bool? assigned, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .WhereIf(assigned == true, x => x.EmployeeId != null)
            .WhereIf(assigned == false, x => x.EmployeeId == null)
            .OrderBy(x => x.MachineNo).ThenBy(x => x.MachineName)
            .ToListAsync(GetCancellationToken(cancellationToken));
}
