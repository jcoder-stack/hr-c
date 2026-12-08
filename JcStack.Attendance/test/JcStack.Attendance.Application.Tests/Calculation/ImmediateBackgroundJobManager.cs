using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Calculation;

/// <summary>测试用：在当前工作单元提交之后执行作业，Run 生命周期仍走真实 Job 类。
/// 跟着提交走而不是入队即执行：线上是事务提交后作业才被取走，入队即执行的替身让作业读不到当前事务刚写的行，
/// 于是「作业看不见刚落库的数据」这类问题在单测里既看不出来，还会把断言带到错误的期望上。</summary>
public class ImmediateBackgroundJobManager : IBackgroundJobManager
{
    private readonly IServiceScopeFactory _scopes;
    private readonly AbpBackgroundJobOptions _options;
    private readonly IUnitOfWorkManager _uow;

    // 用 AsyncLocal 而非实例字段：CaptureWithoutExecuting 的作用域要跟着调用它的测试方法的异步上下文走，不能被其他并发测试共享
    private static readonly AsyncLocal<List<object>?> _capture = new();

    public ImmediateBackgroundJobManager(IServiceScopeFactory scopes, IOptions<AbpBackgroundJobOptions> options, IUnitOfWorkManager uow)
    {
        _scopes = scopes; _options = options.Value; _uow = uow;
    }

    /// <summary>作用域内的入队只记录参数、不执行作业，用于断言「触发了入队」而不关心作业本身的效果。</summary>
    public static CaptureScope CaptureWithoutExecuting()
    {
        var scope = new CaptureScope();
        _capture.Value = scope.Captured;
        return scope;
    }

    public sealed class CaptureScope : IDisposable
    {
        public List<object> Captured { get; } = new();
        public void Dispose() => _capture.Value = null;
    }

    public async Task<string> EnqueueAsync<TArgs>(TArgs args, BackgroundJobPriority priority = BackgroundJobPriority.Normal, TimeSpan? delay = null)
    {
        if (_capture.Value is { } captured)
        {
            captured.Add(args!);
            return Guid.NewGuid().ToString("N");
        }

        if (_uow.Current is { } current)
        {
            current.OnCompleted(() => RunAsync(args));
            return Guid.NewGuid().ToString("N");
        }

        await RunAsync(args);
        return Guid.NewGuid().ToString("N");
    }

    private async Task RunAsync<TArgs>(TArgs args)
    {
        var jobType = _options.GetJob(typeof(TArgs)).JobType;
        using var scope = _scopes.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService(jobType);
        if (job is IAsyncBackgroundJob<TArgs> asyncJob) await asyncJob.ExecuteAsync(args);
        else ((IBackgroundJob<TArgs>)job).Execute(args);
    }
}
