using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Domain.Repositories.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore;

namespace JcStack.Attendance.Request;

public abstract class EfCoreImportedRequestRepository<TRequest> : EfCoreRepository<IAttendanceDbContext, TRequest, Guid>, IImportedRequestRepository<TRequest>
    where TRequest : ImportedRequestBase
{
    protected EfCoreImportedRequestRepository(IDbContextProvider<IAttendanceDbContext> dbContextProvider) : base(dbContextProvider) { }

    /// <summary>子类给出「与 [from, to] 相交」的谓词。</summary>
    protected abstract Expression<Func<TRequest, bool>> IntersectsRange(DateOnly from, DateOnly to);

    /// <summary>子类按各自的日期列投影成重查引用。</summary>
    protected abstract Expression<Func<TRequest, RequestRecheckRef>> ToRecheckRef();

    public virtual async Task<TRequest?> FindByExternalIdAsync(string externalRecordId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).FirstOrDefaultAsync(x => x.ExternalRecordId == externalRecordId, GetCancellationToken(cancellationToken));

    public virtual async Task<List<TRequest>> GetListByExternalIdsAsync(IReadOnlyCollection<string> externalRecordIds, CancellationToken cancellationToken = default)
    {
        var ids = externalRecordIds.ToList();
        if (ids.Count == 0) return new List<TRequest>();
        return await (await GetQueryableAsync()).Where(x => ids.Contains(x.ExternalRecordId)).ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<TRequest>> GetListAsync(Guid? employeeId, DateOnly from, DateOnly to, ImportedRequestStatus? status, IReadOnlyCollection<Guid>? keywordEmployeeIds = null, CancellationToken cancellationToken = default)
        => await Ordered(ApplyFilter(await GetQueryableAsync(), employeeId, from, to, status, keywordEmployeeIds))
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<List<TRequest>> GetPagedListAsync(Guid? employeeId, DateOnly from, DateOnly to, ImportedRequestStatus? status, IReadOnlyCollection<Guid>? keywordEmployeeIds, int skipCount, int maxResultCount, CancellationToken cancellationToken = default)
        => await Ordered(ApplyFilter(await GetQueryableAsync(), employeeId, from, to, status, keywordEmployeeIds))
            .Skip(skipCount).Take(maxResultCount)
            .ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task<long> GetCountAsync(Guid? employeeId, DateOnly from, DateOnly to, ImportedRequestStatus? status, IReadOnlyCollection<Guid>? keywordEmployeeIds, CancellationToken cancellationToken = default)
        => await ApplyFilter(await GetQueryableAsync(), employeeId, from, to, status, keywordEmployeeIds).LongCountAsync(GetCancellationToken(cancellationToken));

    /// <summary>企微记录号大体按时间递增，是这四张表现成的展示序；它并非唯一键，页边界要靠 Id 定死。</summary>
    private static IQueryable<TRequest> Ordered(IQueryable<TRequest> query)
        => query.OrderBy(x => x.ExternalRecordId).ThenBy(x => x.Id);

    protected virtual IQueryable<TRequest> ApplyFilter(IQueryable<TRequest> query, Guid? employeeId, DateOnly from, DateOnly to, ImportedRequestStatus? status, IReadOnlyCollection<Guid>? keywordEmployeeIds)
    {
        var keywordIds = keywordEmployeeIds?.ToList();
        return query
            .Where(IntersectsRange(from, to))
            .WhereIf(employeeId.HasValue, x => x.EmployeeId == employeeId)
            .WhereIf(keywordIds != null, x => keywordIds!.Contains(x.EmployeeId))
            .WhereIf(status.HasValue, x => x.Status == status);
    }

    public virtual async Task<List<TRequest>> GetListByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync()).Where(x => x.ImportBatchId == importBatchId).ToListAsync(GetCancellationToken(cancellationToken));

    public virtual async Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default)
        => await DeleteManyAsync(await GetListByBatchAsync(importBatchId, cancellationToken), cancellationToken: cancellationToken);

    public virtual async Task<List<Guid>> GetEmployeeIdsAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds?.ToList();
        return await (await GetQueryableAsync())
            .Where(IntersectsRange(from, to))
            .Where(x => x.Status == ImportedRequestStatus.Approved)
            .WhereIf(ids != null, x => ids!.Contains(x.EmployeeId))
            .Select(x => x.EmployeeId).Distinct().ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<RequestRecheckRef>> GetRecheckCandidatesAsync(DateTime submittedBeforeUtc, DateOnly from, IReadOnlyCollection<Guid>? employeeIds = null, DateTime? submittedFromUtc = null, CancellationToken cancellationToken = default)
    {
        var ids = employeeIds?.ToList();
        return await (await GetQueryableAsync())
            .Where(IntersectsRange(from, DateOnly.MaxValue))
            .Where(x => x.Status == ImportedRequestStatus.Approved || x.Status == ImportedRequestStatus.Pending)
            .Where(x => x.CorrectionId == null && x.SubmittedAtUtc != null && (x.SubmittedAtUtc < submittedBeforeUtc || (submittedFromUtc != null && x.SubmittedAtUtc >= submittedFromUtc)))
            .WhereIf(ids != null, x => ids!.Contains(x.EmployeeId))
            .Select(ToRecheckRef())
            .ToListAsync(GetCancellationToken(cancellationToken));
    }

    public virtual async Task<List<Guid>> GetImportBatchIdsAsync(Guid employeeId, CancellationToken cancellationToken = default)
        => await (await GetQueryableAsync())
            .Where(x => x.EmployeeId == employeeId && x.ImportBatchId != null)
            .Select(x => x.ImportBatchId!.Value).Distinct().ToListAsync(GetCancellationToken(cancellationToken));
}

public class EfCoreLeaveRequestRepository : EfCoreImportedRequestRepository<LeaveRequest>, ILeaveRequestRepository
{
    public EfCoreLeaveRequestRepository(IDbContextProvider<IAttendanceDbContext> p) : base(p) { }
    protected override Expression<Func<LeaveRequest, bool>> IntersectsRange(DateOnly from, DateOnly to) => x => x.DateFrom <= to && x.DateTo >= from;
    protected override Expression<Func<LeaveRequest, RequestRecheckRef>> ToRecheckRef() => x => new RequestRecheckRef(x.ExternalRecordId, x.EmployeeId, x.DateFrom, x.DateTo);
}

public class EfCoreOutingRequestRepository : EfCoreImportedRequestRepository<OutingRequest>, IOutingRequestRepository
{
    public EfCoreOutingRequestRepository(IDbContextProvider<IAttendanceDbContext> p) : base(p) { }
    protected override Expression<Func<OutingRequest, bool>> IntersectsRange(DateOnly from, DateOnly to) => x => x.DateFrom <= to && x.DateTo >= from;
    protected override Expression<Func<OutingRequest, RequestRecheckRef>> ToRecheckRef() => x => new RequestRecheckRef(x.ExternalRecordId, x.EmployeeId, x.DateFrom, x.DateTo);
}

public class EfCoreBusinessTripRequestRepository : EfCoreImportedRequestRepository<BusinessTripRequest>, IBusinessTripRequestRepository
{
    public EfCoreBusinessTripRequestRepository(IDbContextProvider<IAttendanceDbContext> p) : base(p) { }
    protected override Expression<Func<BusinessTripRequest, bool>> IntersectsRange(DateOnly from, DateOnly to) => x => x.DateFrom <= to && x.DateTo >= from;
    protected override Expression<Func<BusinessTripRequest, RequestRecheckRef>> ToRecheckRef() => x => new RequestRecheckRef(x.ExternalRecordId, x.EmployeeId, x.DateFrom, x.DateTo);
}

public class EfCoreMakeupRequestRepository : EfCoreImportedRequestRepository<MakeupRequest>, IMakeupRequestRepository
{
    public EfCoreMakeupRequestRepository(IDbContextProvider<IAttendanceDbContext> p) : base(p) { }
    protected override Expression<Func<MakeupRequest, bool>> IntersectsRange(DateOnly from, DateOnly to) => x => x.Date >= from && x.Date <= to;
    protected override Expression<Func<MakeupRequest, RequestRecheckRef>> ToRecheckRef() => x => new RequestRecheckRef(x.ExternalRecordId, x.EmployeeId, x.Date, x.Date);
}
