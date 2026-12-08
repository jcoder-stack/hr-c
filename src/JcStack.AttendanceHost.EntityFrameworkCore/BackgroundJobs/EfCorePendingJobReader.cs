using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JcStack.Attendance.Schedule;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;

namespace JcStack.AttendanceHost.BackgroundJobs;

/// <summary>把「按作业名筛选」下推到作业表本身的查询，替换模块默认的整表拉取实现，
/// 避免重算期间几百条别的作业把封账要看的重排作业挤出结果之外。</summary>
[Dependency(ReplaceServices = true)]
public class EfCorePendingJobReader : IPendingJobReader, ITransientDependency
{
    private readonly IRepository<BackgroundJobRecord, Guid> _jobRecords;

    public EfCorePendingJobReader(IRepository<BackgroundJobRecord, Guid> jobRecords)
    {
        _jobRecords = jobRecords;
    }

    public async Task<IReadOnlyList<PendingJob>> GetWaitingAsync(string jobName, CancellationToken cancellationToken = default)
    {
        var jobs = await _jobRecords.GetListAsync(job => job.JobName == jobName && !job.IsAbandoned,
            cancellationToken: cancellationToken);
        return jobs.Select(job => new PendingJob(job.Id, job.JobArgs)).ToList();
    }
}
