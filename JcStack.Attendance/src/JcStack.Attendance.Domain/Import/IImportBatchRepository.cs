using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Import;

public interface IImportBatchRepository : IBasicRepository<ImportBatch, Guid>
{
    /// <summary><paramref name="origin"/> 为空时不按来源过滤。</summary>
    Task<List<ImportBatch>> GetPagedListAsync(ImportKind? kind, string? filter, int skipCount, int maxResultCount, ImportBatchOrigin? origin = null, CancellationToken cancellationToken = default);
    /// <summary>同类最新的一次实跑且未回滚的批次；回滚只能从它开始往回退。<paramref name="origin"/> 为空时不按来源过滤；按人批次不计入。</summary>
    Task<ImportBatch?> FindLatestAsync(ImportKind kind, ImportBatchOrigin? origin = null, CancellationToken cancellationToken = default);
    /// <summary>该种类最新一次数据区间与 [from, to] 相交的实跑未回滚批次；工作台据它提示导入是否偏窄或偏早。<paramref name="origin"/> 为空时不按来源过滤；按人批次不计入。</summary>
    Task<ImportBatch?> FindLatestIntersectingAsync(ImportKind kind, DateOnly from, DateOnly to, ImportBatchOrigin? origin = null, CancellationToken cancellationToken = default);

    /// <summary>已导入的打卡数据截止到哪天（整体批次里最晚的数据截止日）；从没导过打卡为空。按人批次（<c>EmployeeId</c> 有值）不计入，它们只说明那个人的数据到哪天。</summary>
    Task<DateOnly?> GetPunchDataEndAsync(CancellationToken cancellationToken = default);
    /// <summary>上传的打卡文件覆盖到哪天；接口同步的批次不算，它们推进的是打卡数据终点，不代表有文件。</summary>
    Task<DateOnly?> GetUploadedPunchDataEndAsync(CancellationToken cancellationToken = default);
    /// <summary>这些员工各自按人批次的打卡数据截止日；没有按人批次的员工不在结果里。</summary>
    Task<Dictionary<Guid, DateOnly>> GetEmployeePunchDataEndsAsync(IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken = default);
    /// <summary>这名员工数据区间与 [from, to] 相交的实跑按人批次里 <c>LastModificationTime ?? CreationTime</c> 的最大值；没有为空。</summary>
    Task<DateTime?> GetEmployeeLastSyncedAtAsync(Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>数据区间与 [from, to] 相交的整体批次（不含按人批次）里 <c>LastModificationTime ?? CreationTime</c> 的最大值；回滚会写 LastModificationTime，因此也覆盖回滚。没有任何新增 / 更新 / 撤销的同步批次不计入。</summary>
    Task<DateTime?> GetLastChangedAtAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>数据区间与 [from, to] 相交的一线文员表批次最近一次导入或回滚的时间；没有为空。文员表不进核算，但文员加班行会经加班核对进月汇总。</summary>
    Task<DateTime?> GetLastFrontlineSheetChangedAtAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(ImportKind? kind, string? filter, ImportBatchOrigin? origin = null, CancellationToken cancellationToken = default);
    /// <summary>各导入种类在 [from, to] 内的覆盖情况（不含按人批次）；一次都没导过的种类不出现在结果里。</summary>
    Task<List<ImportCoverage>> GetCoverageAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>某批次因某种原因跳过的行数；批次列表查询不预加载 Skips 导航属性，按需单查。</summary>
    Task<int> GetSkipCountAsync(Guid batchId, ImportSkipReason reason, CancellationToken cancellationToken = default);

    /// <summary>[from, to] 内已实跑且未回滚的 HR 花名册批次所属月份（月首日）。</summary>
    Task<List<DateOnly>> GetHrRosterMonthsAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>已实跑且未回滚的 HR 花名册里最晚的月份（月首日）；从没导过为空。</summary>
    Task<DateOnly?> FindLatestHrRosterMonthAsync(CancellationToken cancellationToken = default);
    /// <summary>已实跑且未回滚的 HR 花名册里最早的月份（月首日）；从没导过为空。</summary>
    Task<DateOnly?> FindEarliestHrRosterMonthAsync(CancellationToken cancellationToken = default);
    /// <summary>这些批次里状态为已导入（未回滚、未失败）的子集，按批次创建时间升序。</summary>
    Task<List<ImportBatchRef>> GetImportedRefsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>按 Id 批量取批次；默认不预加载 Rows / Skips，供只需要文件名等基本字段的场景使用。</summary>
    Task<List<ImportBatch>> GetListByIdsAsync(IReadOnlyCollection<Guid> ids, bool includeDetails = false, CancellationToken cancellationToken = default);

    /// <summary>这些批次的整批警告行（<c>RowNo == 0</c> 且结果为警告），按批次、行 Id 排序；任务页轮询只需要它们，不能把逐行明细整批读出来。</summary>
    Task<List<ImportBatchRow>> GetBatchWarningRowsAsync(IReadOnlyCollection<Guid> batchIds, CancellationToken cancellationToken = default);
}
