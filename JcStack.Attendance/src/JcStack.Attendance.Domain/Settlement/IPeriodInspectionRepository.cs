using System;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Settlement;

public interface IPeriodInspectionRepository : IBasicRepository<PeriodInspection, Guid>
{
    Task<PeriodInspection?> FindByCodeAsync(string periodCode, CancellationToken cancellationToken = default);
}
