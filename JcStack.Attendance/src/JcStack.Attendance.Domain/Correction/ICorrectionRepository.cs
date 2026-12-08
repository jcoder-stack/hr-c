using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Correction;

public interface ICorrectionRepository : IBasicRepository<AttendanceCorrection, Guid>
{
    /// <summary>与 [from, to] 相交的纠正记录；<paramref name="activeOnly"/> 为 false 时连已作废的一并返回，供页面展示留痕。</summary>
    Task<List<AttendanceCorrection>> GetListByEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to, bool activeOnly, CancellationToken cancellationToken = default);
    Task<List<AttendanceCorrection>> GetListInRangeAsync(DateOnly from, DateOnly to, bool activeOnly, CancellationToken cancellationToken = default);
    Task<List<AttendanceCorrection>> GetPagedListAsync(DateOnly periodFrom, DateOnly periodTo, Guid? employeeId, CorrectionKind? kind, CorrectionStatus? status,
        int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(DateOnly periodFrom, DateOnly periodTo, Guid? employeeId, CorrectionKind? kind, CorrectionStatus? status, CancellationToken cancellationToken = default);
    /// <summary>核算要用的那两种：生效中的判定日结果与作废打卡。</summary>
    Task<List<AttendanceCorrection>> GetCalculationEffectsAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>与 [from, to] 相交的生效中的确认；确认不参与核算，只在重算后比对判定是否变化。</summary>
    Task<List<AttendanceCorrection>> GetActiveConfirmationsAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
}
