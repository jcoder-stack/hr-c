using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Settlement;

public interface IAttendancePeriodRepository : IBasicRepository<AttendancePeriod, Guid>
{
    Task<AttendancePeriod?> FindByCodeAsync(string code, CancellationToken cancellationToken = default);
    Task<List<AttendancePeriod>> GetListAsync(DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default);
    Task<List<ClosedRange>> GetClosedRangesAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<AttendancePeriod?> GetContainingAsync(DateOnly date, CancellationToken cancellationToken = default);
}
