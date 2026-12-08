using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Import;

/// <summary>
/// 推进批量导入一步，需要时把自己重新排上队。同一任务的推进必须串行：执行器偶尔重复拾取，拿不到锁的那一个稍后再来。
/// 不能直接退出：持锁的那一个可能正要结束（返回不再推进），此时这一条就是唯一会接着推进的；多出来的一条链无害，每步都重新读任务状态。
/// </summary>
public class AdvanceBulkImportJob : AsyncBackgroundJob<AdvanceBulkImportArgs>, ITransientDependency
{
    private readonly ICurrentTenant _currentTenant;
    private readonly BulkImportRunner _runner;
    private readonly IBackgroundJobManager _jobs;
    private readonly IAbpDistributedLock _lock;
    private readonly IOptions<AttendanceBulkImportOptions> _options;

    public AdvanceBulkImportJob(ICurrentTenant currentTenant, BulkImportRunner runner, IBackgroundJobManager jobs, IAbpDistributedLock distributedLock,
        IOptions<AttendanceBulkImportOptions> options)
    {
        _currentTenant = currentTenant; _runner = runner; _jobs = jobs; _lock = distributedLock; _options = options;
    }

    public override async Task ExecuteAsync(AdvanceBulkImportArgs args)
    {
        using (_currentTenant.Change(args.TenantId))
        {
            TimeSpan? next;
            await using (var handle = await _lock.TryAcquireAsync($"Attendance:BulkImport:{args.TaskId:N}"))
            {
                next = handle == null ? _options.Value.PollDelay : await _runner.AdvanceAsync(args.TaskId);
            }
            if (next is { } delay) await _jobs.EnqueueAsync(args, delay: delay > TimeSpan.Zero ? delay : null);
        }
    }
}
