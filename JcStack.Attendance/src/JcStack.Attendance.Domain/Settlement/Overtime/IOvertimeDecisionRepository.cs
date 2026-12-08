using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Settlement;

public interface IOvertimeDecisionRepository : IBasicRepository<OvertimeDecision, Guid>
{
    /// <summary><paramref name="employeeIds"/> 为空即不限员工。</summary>
    Task<List<OvertimeDecision>> GetListAsync(IReadOnlyCollection<Guid>? employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}
