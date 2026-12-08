using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Volo.Abp.Domain.Repositories;

namespace JcStack.Attendance.OvertimeMachine;

public interface IOvertimeMachinePunchRepository : IBasicRepository<OvertimeMachinePunch, Guid>
{
    Task<List<OvertimeMachinePunch>> GetListAsync(IReadOnlyCollection<Guid> personIds, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);
    /// <summary>每个刷卡人的卡数与首末日期；没有卡的人不在结果里。</summary>
    Task<List<OvertimeMachineCardStats>> GetStatsAsync(CancellationToken cancellationToken = default);
    /// <summary>所有刷卡人里最晚一张卡的日期；一张卡都没有为空。</summary>
    Task<DateOnly?> GetLastDateAsync(CancellationToken cancellationToken = default);
    Task DeleteByBatchAsync(Guid batchId, CancellationToken cancellationToken = default);
}

public sealed record OvertimeMachineCardStats(Guid PersonId, int Count, DateOnly FirstDate, DateOnly LastDate);
