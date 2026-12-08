using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.Sync;

public interface IWeComUnwrittenPunchRepository : IBasicRepository<WeComUnwrittenPunch, Guid>
{
    Task<List<WeComUnwrittenPunch>> GetListAsync(IReadOnlyCollection<Guid> employeeIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>删掉这些人这些天里时刻不早于 fromUtc 的旧行，再写入 punches。</summary>
    Task ReplaceAsync(IReadOnlyCollection<Guid> employeeIds, IReadOnlyCollection<DateOnly> dates, DateTime fromUtc, IReadOnlyCollection<WeComUnwrittenPunch> punches, CancellationToken cancellationToken = default);
}
