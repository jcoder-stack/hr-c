using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace JcStack.Attendance.Schedule;

/// <summary>按作业名读取排队中的作业。排队表可能同时挤着几百条其他类型的作业，
/// 实现必须把「按名筛选」下推到能覆盖全表的地方，不能先截断再在内存里过滤。</summary>
public interface IPendingJobReader
{
    Task<IReadOnlyList<PendingJob>> GetWaitingAsync(string jobName, CancellationToken cancellationToken = default);
}

/// <summary>排队中一条作业的最小信息：反序列化参数所需的 Id 与原始 JobArgs。</summary>
public sealed record PendingJob(Guid Id, string JobArgs);
