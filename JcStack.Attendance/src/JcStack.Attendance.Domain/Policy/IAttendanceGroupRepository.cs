using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Policy;

public interface IAttendanceGroupRepository : IBasicRepository<AttendanceGroup, Guid>
{
    Task<AttendanceGroup?> FindByCodeAsync(string code, bool includeDetails = true, CancellationToken cancellationToken = default);
    Task<List<AttendanceGroup>> GetListByIdsAsync(IReadOnlyCollection<Guid> ids, bool includeDetails = false, CancellationToken cancellationToken = default);
    Task<List<AttendanceGroup>> GetActiveListAsync(CancellationToken cancellationToken = default);
    /// <summary>排班模式引用了该班次的考勤组，含已停用的。</summary>
    Task<List<AttendanceGroup>> GetListReferencingShiftAsync(Guid shiftId, CancellationToken cancellationToken = default);
    Task<List<AttendanceGroup>> GetPagedListAsync(string? filter, bool? isActive, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(string? filter, bool? isActive, CancellationToken cancellationToken = default);
}
