using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Request;

public interface IOvertimeRequestRepository : IBasicRepository<OvertimeRequest, Guid>
{
    /// <summary><paramref name="employeeIds"/> 为空即不限员工。</summary>
    Task<List<OvertimeRequest>> GetListAsync(IReadOnlyCollection<Guid>? employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<List<OvertimeRequest>> GetListByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
}
