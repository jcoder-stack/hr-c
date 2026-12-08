using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Schedule;

public interface IOffScheduleReviewRepository : IBasicRepository<OffScheduleReview, Guid>
{
    /// <summary><paramref name="employeeIds"/> 为 null 表示不按员工过滤。</summary>
    Task<List<OffScheduleReview>> GetListAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds = null, CancellationToken cancellationToken = default);
    /// <summary>同一人天正常只有一条；host 侧 TenantId 为 null，唯一索引拦不住并发首次标记，可能多出几条，调用方要全部处理。</summary>
    Task<List<OffScheduleReview>> GetListAsync(Guid employeeId, DateOnly date, CancellationToken cancellationToken = default);
}
