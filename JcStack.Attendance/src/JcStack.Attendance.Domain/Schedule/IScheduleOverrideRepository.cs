using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Periods;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Schedule;

public interface IScheduleOverrideRepository : IBasicRepository<ScheduleOverride, Guid>
{
    Task<ScheduleOverride?> FindAsync(ScheduleOverrideScope scope, Guid targetId, DateOnly date, CancellationToken cancellationToken = default);
    Task<List<ScheduleOverride>> GetListInRangeAsync(IReadOnlyCollection<Guid> targetIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    Task<List<ScheduleOverride>> GetListByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
    Task DeleteByBatchAsync(Guid importBatchId, CancellationToken cancellationToken = default);
    /// <summary><paramref name="keywordEmployeeIds"/> 为 null 表示不按关键字过滤，空集合表示关键字没匹配到任何员工。</summary>
    Task<List<ScheduleOverride>> GetPagedListAsync(ScheduleOverrideScope? scope, Guid? targetId, DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? keywordEmployeeIds, int skipCount, int maxResultCount, string? sorting, CancellationToken cancellationToken = default);
    Task<long> GetCountAsync(ScheduleOverrideScope? scope, Guid? targetId, DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? keywordEmployeeIds, CancellationToken cancellationToken = default);
    /// <summary>引用该班次的行数；日期落在 <paramref name="excluding"/> 任一区间内的不计。</summary>
    Task<int> CountByShiftAsync(Guid shiftId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default);
    /// <summary>按考勤组设的例外中指向该组的行数；日期落在 <paramref name="excluding"/> 任一区间内的不计。</summary>
    Task<int> CountByGroupAsync(Guid groupId, IReadOnlyList<ClosedRange> excluding, CancellationToken cancellationToken = default);
}
