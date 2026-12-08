using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Settlement;

public interface IEmployeePeriodSummaryRepository : IBasicRepository<EmployeePeriodSummary, Guid>
{
    Task<EmployeePeriodSummary?> FindAsync(Guid periodId, Guid employeeId, CancellationToken cancellationToken = default);
    Task<List<EmployeePeriodSummary>> GetListByPeriodAsync(Guid periodId, CancellationToken cancellationToken = default);
    Task<List<EmployeePeriodSummary>> GetPagedListAsync(PeriodSummaryQuery query, string? sorting, int skip, int max, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(PeriodSummaryQuery query, CancellationToken cancellationToken = default);
    Task DeleteByPeriodExceptAsync(Guid periodId, IReadOnlyCollection<Guid> keepEmployeeIds, CancellationToken cancellationToken = default);
}
