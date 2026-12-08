using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.OvertimeMachine;

public interface IOvertimeMachinePersonRepository : IBasicRepository<OvertimeMachinePerson, Guid>
{
    /// <summary><paramref name="assigned"/> 为空即不限；true 只取已对应员工的，false 只取待对应的。</summary>
    Task<List<OvertimeMachinePerson>> GetListAsync(bool? assigned, CancellationToken cancellationToken = default);
}
