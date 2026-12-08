using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Schedule;

/// <summary>默认实现：从 <see cref="IBackgroundJobStore"/> 取回全部排队作业后按名筛选。
/// 生产环境的作业表由数据库支撑时，宿主应替换为按 JobName 下推查询的实现，避免整表拉取到内存。</summary>
public class StorePendingJobReader : IPendingJobReader, ITransientDependency
{
    private readonly IBackgroundJobStore _store;
    private readonly AbpBackgroundJobWorkerOptions _workerOptions;

    public StorePendingJobReader(IBackgroundJobStore store, IOptions<AbpBackgroundJobWorkerOptions> workerOptions)
    {
        _store = store;
        _workerOptions = workerOptions.Value;
    }

    public async Task<IReadOnlyList<PendingJob>> GetWaitingAsync(string jobName, CancellationToken cancellationToken = default)
    {
        var waiting = await _store.GetWaitingJobsAsync(_workerOptions.ApplicationName, int.MaxValue);
        return waiting.Where(job => job.JobName == jobName)
            .Select(job => new PendingJob(job.Id, job.JobArgs))
            .ToList();
    }
}
