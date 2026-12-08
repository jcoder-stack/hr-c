using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.OvertimeMachine;

public interface IOvertimeMachineRuleRepository : IBasicRepository<OvertimeMachineRule, Guid>
{
    Task<List<OvertimeMachineRule>> GetListAsync(CancellationToken cancellationToken = default);
}
