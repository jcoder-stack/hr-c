using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Dynamic.Core;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Correction;

public class EfCoreCorrectionRepository : EfCoreRepository<IAttendanceDbContext, AttendanceCorrection, Guid>, ICorrectionRepository
{
    private static readonly string[] SortFields =
    {
        nameof(AttendanceCorrection.DateFrom), nameof(AttendanceCorrection.Kind), nameof(AttendanceCorrection.Status),
        nameof(AttendanceCorrection.EmployeeId), nameof(AttendanceCorrection.CreationTime)
    };

    public EfCoreCorrectionRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    public virtual async Task<List<AttendanceCorrection>> GetListByEmployeeAsync(Guid employeeId, DateOnly from, DateOnly to, bool activeOnly, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.EmployeeId == employeeId && x.DateFrom <= to && x.DateTo >= from)
            .WhereIf(activeOnly, x => x.Status == CorrectionStatus.Active)
            .OrderBy(x => x.DateFrom)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<AttendanceCorrection>> GetListInRangeAsync(DateOnly from, DateOnly to, bool activeOnly, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.DateFrom <= to && x.DateTo >= from)
            .WhereIf(activeOnly, x => x.Status == CorrectionStatus.Active)
            .OrderBy(x => x.DateFrom)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<AttendanceCorrection>> GetPagedListAsync(DateOnly periodFrom, DateOnly periodTo, Guid? employeeId, CorrectionKind? kind, CorrectionStatus? status,
        int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), periodFrom, periodTo, employeeId, kind, status)
            .OrderBy(SortingNormalizer.Normalize(sorting, SortFields, nameof(AttendanceCorrection.DateFrom)))
            .ThenBy(x => x.Id)
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetCountAsync(DateOnly periodFrom, DateOnly periodTo, Guid? employeeId, CorrectionKind? kind, CorrectionStatus? status, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), periodFrom, periodTo, employeeId, kind, status).LongCountAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<AttendanceCorrection>> GetCalculationEffectsAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds.ToList();
        if (ids.Count == 0) return new List<AttendanceCorrection>();
        return await (await GetQueryableAsync())
            .Where(x => ids.Contains(x.EmployeeId) && x.DateFrom <= to && x.DateTo >= from
                && x.Status == CorrectionStatus.Active
                && (x.Kind == CorrectionKind.ExcuseDay || x.Kind == CorrectionKind.VoidPunch || x.Kind == CorrectionKind.AddPunch || x.Kind == CorrectionKind.ConfirmSchedule || x.Kind == CorrectionKind.LeaveDuration || x.Kind == CorrectionKind.ClerkDay))
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<AttendanceCorrection>> GetActiveConfirmationsAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.EmployeeId == employeeId && x.DateFrom <= to && x.DateTo >= from
                && x.Status == CorrectionStatus.Active && x.Kind == CorrectionKind.Confirm)
            .ToListAsync(GetCancellationToken(cancellationToken));

    protected virtual IQueryable<AttendanceCorrection> ApplyFilter(IQueryable<AttendanceCorrection> query, DateOnly periodFrom, DateOnly periodTo, Guid? employeeId, CorrectionKind? kind, CorrectionStatus? status)
        => query
            .Where(x => x.DateFrom <= periodTo && x.DateTo >= periodFrom)
            .WhereIf(employeeId.HasValue, x => x.EmployeeId == employeeId)
            .WhereIf(kind.HasValue, x => x.Kind == kind)
            .WhereIf(status.HasValue, x => x.Status == status);
}
