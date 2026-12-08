using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Punch;

public interface IPunchRecordRepository : IBasicRepository<PunchRecord, Guid>
{
    Task<PunchRecord?> FindByExternalIdAsync(PunchSource source, string externalRecordId, CancellationToken cancellationToken = default);
    /// <summary>不限来源按外部编号找该员工的卡：同一张企微卡重新导入后 Id 会变，作废打卡的纠正靠外部编号重新定位。</summary>
    Task<PunchRecord?> FindByExternalRecordIdAsync(Guid employeeId, string externalRecordId, CancellationToken cancellationToken = default);
    Task<List<PunchRecord>> GetListByExternalIdsAsync(PunchSource source, IReadOnlyCollection<string> externalRecordIds, CancellationToken cancellationToken = default);
    /// <summary><paramref name="keywordEmployeeIds"/> 为 null 表示不按关键字过滤，空集合表示关键字没命中任何员工。</summary>
    Task<List<PunchRecord>> GetListAsync(Guid? employeeId, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<Guid>? keywordEmployeeIds = null, CancellationToken cancellationToken = default);
    /// <summary>列表页取一页。<paramref name="keywordEmployeeIds"/> 的 null 与空集合含义同 <see cref="GetListAsync"/>。</summary>
    Task<List<PunchRecord>> GetPagedListAsync(Guid? employeeId, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<Guid>? keywordEmployeeIds, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(Guid? employeeId, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<Guid>? keywordEmployeeIds, CancellationToken cancellationToken = default);
    Task<List<PunchRecord>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);
    /// <summary>区间内该员工已有打卡的时刻（截到分钟），供补卡去重。</summary>
    Task<HashSet<DateTime>> GetExistingMinutesAsync(Guid employeeId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);
    /// <summary>区间内多名员工已有打卡的时刻（截到分钟，按员工分组），供打卡导入按补卡占用去重。</summary>
    Task<Dictionary<Guid, HashSet<DateTime>>> GetExistingMinutesAsync(IReadOnlyCollection<Guid> employeeIds, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);
    /// <summary>区间内接口写入的卡（只读），供同步比对。</summary>
    Task<List<ApiSyncedPunch>> GetApiSyncedAsync(IReadOnlyCollection<Guid> employeeIds, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default);
    Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
    Task DeleteByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);
    /// <summary>区间内有打卡记录的员工 Id（去重）。</summary>
    Task<List<Guid>> GetEmployeeIdsWithPunchesAsync(DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default);
    /// <summary>每人最后一张卡的时刻，不限日期；从没打过卡的人不在结果里。</summary>
    Task<Dictionary<Guid, DateTime>> GetLastPunchTimesAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken = default);
    /// <summary>该员工打卡记录所在的导入批次 Id（去重，不含无批次的人工补卡）。</summary>
    Task<List<Guid>> GetImportBatchIdsAsync(Guid employeeId, CancellationToken cancellationToken = default);
}
