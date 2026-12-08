using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Request;

public interface IImportedRequestRepository<TRequest> : IBasicRepository<TRequest, Guid> where TRequest : ImportedRequestBase
{
    Task<TRequest?> FindByExternalIdAsync(string externalRecordId, CancellationToken cancellationToken = default);
    Task<List<TRequest>> GetListByExternalIdsAsync(IReadOnlyCollection<string> externalRecordIds, CancellationToken cancellationToken = default);
    /// <summary>按本地日期区间相交查询（子类各自的 DateFrom/DateTo 或 Date）。
    /// <paramref name="keywordEmployeeIds"/> 为 null 表示不按关键字过滤，空集合表示关键字没命中任何员工。</summary>
    Task<List<TRequest>> GetListAsync(Guid? employeeId, DateOnly from, DateOnly to, ImportedRequestStatus? status, IReadOnlyCollection<Guid>? keywordEmployeeIds = null, CancellationToken cancellationToken = default);
    /// <summary>列表页取一页，条件同 <see cref="GetListAsync"/>。</summary>
    Task<List<TRequest>> GetPagedListAsync(Guid? employeeId, DateOnly from, DateOnly to, ImportedRequestStatus? status, IReadOnlyCollection<Guid>? keywordEmployeeIds, int skipCount, int maxResultCount, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(Guid? employeeId, DateOnly from, DateOnly to, ImportedRequestStatus? status, IReadOnlyCollection<Guid>? keywordEmployeeIds, CancellationToken cancellationToken = default);
    Task<List<TRequest>> GetListByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
    Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
    /// <summary>区间内已通过审批、与 [from, to] 相交的申请所属员工 Id（去重）。</summary>
    Task<List<Guid>> GetEmployeeIdsAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default);
    /// <summary>该员工的申请记录所在的导入批次 Id（去重，不含无批次的人工补录）。</summary>
    Task<List<Guid>> GetImportBatchIdsAsync(Guid employeeId, CancellationToken cancellationToken = default);
    /// <summary>需要按单号重查的企微单：状态为已通过或审批中、提交时间早于 <paramref name="submittedBeforeUtc"/>、
    /// 日期区间结束不早于 <paramref name="from"/>；不含 HR 人工补的单。<paramref name="employeeIds"/> 为 null 表示不限员工。
    /// <paramref name="submittedFromUtc"/> 非空时，提交不早于它的单也算：列表窗口有终点时，这些单同样列不到。</summary>
    Task<List<RequestRecheckRef>> GetRecheckCandidatesAsync(DateTime submittedBeforeUtc, DateOnly from, IReadOnlyCollection<Guid>? employeeIds = null, DateTime? submittedFromUtc = null, CancellationToken cancellationToken = default);
}

/// <summary>待重查的企微单：单号、员工与日期区间。</summary>
public sealed record RequestRecheckRef(string ExternalRecordId, Guid EmployeeId, DateOnly DateFrom, DateOnly DateTo);

public interface ILeaveRequestRepository : IImportedRequestRepository<LeaveRequest> { }
public interface IOutingRequestRepository : IImportedRequestRepository<OutingRequest> { }
public interface IBusinessTripRequestRepository : IImportedRequestRepository<BusinessTripRequest> { }
public interface IMakeupRequestRepository : IImportedRequestRepository<MakeupRequest> { }
