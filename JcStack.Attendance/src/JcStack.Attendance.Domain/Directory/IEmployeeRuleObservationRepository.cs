using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Directory;

public interface IEmployeeRuleObservationRepository : IBasicRepository<EmployeeRuleObservation, Guid>
{
    /// <summary>取这些员工的观测；给了日期就只取区间内的，观测表随导入无界增长，重并不该把全部历史拉进内存。</summary>
    Task<List<EmployeeRuleObservation>> GetListByEmployeesAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly? from = null, DateOnly? to = null,
        CancellationToken cancellationToken = default);

    /// <summary>区间内有接口来源（<see cref="EmployeeRuleObservation.WeComRuleId"/> 非空）观测的日子，不算 <paramref name="excludedEmployeeIds"/> 的；用来判断这一天的企微日报是否已生成。</summary>
    Task<List<DateOnly>> GetApiObservedDatesAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid> excludedEmployeeIds, CancellationToken cancellationToken = default);

    /// <summary>区间内有观测的人天，不论来源；<paramref name="employeeIds"/> 为 null 不限人。</summary>
    Task<List<(Guid EmployeeId, DateOnly Date)>> GetObservedDaysAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, CancellationToken cancellationToken = default);

    /// <summary>每人一条：<paramref name="before"/> 之前（不含当天）最近的观测，同一天取最后写入的；没有观测的人不在里面。</summary>
    Task<List<EmployeeRuleObservation>> GetLatestBeforeAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly before, CancellationToken cancellationToken = default);

    /// <summary>这些员工在区间内每人每天最后写入的一条观测，只在它属于接口同步批次时返回；同步批次据此跳过与它相同的观测。</summary>
    Task<List<EmployeeRuleObservation>> GetLatestSyncedPerDayAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to,
        CancellationToken cancellationToken = default);

    Task<List<Guid>> GetEmployeeIdsByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);

    /// <summary>本批观测覆盖的日期区间；没有观测时为 null。</summary>
    Task<(DateOnly From, DateOnly To)?> GetDateRangeByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);

    /// <summary>删除立即落库：调用方紧接着要按剩余观测重并规则段。</summary>
    Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
}
