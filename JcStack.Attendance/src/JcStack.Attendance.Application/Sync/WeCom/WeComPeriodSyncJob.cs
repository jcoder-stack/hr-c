using System;
using System.Threading.Tasks;
using JcStack.Attendance.Localization;
using JcStack.Attendance.Settlement;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Localization;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Sync;

/// <summary>在目标租户下执行一次整期企微同步。同步过程中的失败原因由 Runner 写；这里切租户、复核前置条件，
/// 吞掉失败（不重试），并保证记录不会停在排队或运行中——Runner 没能写下结果时由这里补上。结束后无论成败都排一次巡检。</summary>
public class WeComPeriodSyncJob : AsyncBackgroundJob<WeComPeriodSyncArgs>, ITransientDependency
{
    private readonly ICurrentTenant _currentTenant;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IAttendancePeriodRepository _periods;
    private readonly ISyncRunRepository _runs;
    private readonly WeComPeriodSyncGate _gate;
    private readonly WeComAttendanceSyncRunner _runner;
    private readonly IBackgroundJobManager _jobs;
    private readonly IStringLocalizer<AttendanceResource> _localizer;
    private readonly IClock _clock;
    private readonly ISettingProvider _settings;
    private readonly SyncFailureDescriber _failures;

    public WeComPeriodSyncJob(ICurrentTenant currentTenant, IUnitOfWorkManager unitOfWorkManager, IAttendancePeriodRepository periods, ISyncRunRepository runs,
        WeComPeriodSyncGate gate, WeComAttendanceSyncRunner runner, IBackgroundJobManager jobs, IStringLocalizer<AttendanceResource> localizer, IClock clock, ISettingProvider settings,
        SyncFailureDescriber failures)
    {
        _currentTenant = currentTenant; _unitOfWorkManager = unitOfWorkManager; _periods = periods; _runs = runs; _gate = gate; _runner = runner;
        _jobs = jobs; _localizer = localizer; _clock = clock; _settings = settings; _failures = failures;
    }

    public override async Task ExecuteAsync(WeComPeriodSyncArgs args)
    {
        using (_currentTenant.Change(args.TenantId))
        {
            try
            {
                await RunAsync(args);
            }
            catch (Exception ex)
            {
                // 框架重试只会不断新增请求；Runner 通常已记下原因，它没能写成（如数据库抖动）时记录还停在排队或运行中，这里补上
                Logger.LogWarning(ex, "WeCom period sync {RunId} of {PeriodCode} ended with a failure and is not retried", args.RunId, args.PeriodCode);
                await TryFailUnfinishedAsync(args.RunId, ex);
            }
            await _jobs.EnqueueAsync(new InspectPeriodArgs(args.TenantId, args.PeriodCode));
        }
    }

    private async Task RunAsync(WeComPeriodSyncArgs args)
    {
        // 读取阶段单独收尾：Runner 自己开 requiresNew 工作单元，外层不能留着未提交的事务或连接
        // 后台作业没有请求文化，不指定会落到资源的默认语言；按租户默认语言出文本
        var language = await _settings.GetOrNullAsync(LocalizationSettingNames.DefaultLanguage);
        using var culture = CultureHelper.Use(string.IsNullOrWhiteSpace(language) ? "zh-Hans" : language);
        string? blockedReason;
        AttendancePeriod? period;
        (PeriodSyncBlock Block, DateOnly? From, DateOnly? To) plan = default;
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            period = await _periods.FindByCodeAsync(args.PeriodCode);
            if (period == null) blockedReason = _localizer["Sync:PeriodGone"].Value;
            else
            {
                plan = await _gate.EvaluateAsync(period);
                blockedReason = plan.Block == PeriodSyncBlock.None ? null : _localizer[$"Sync:PeriodBlocked:{plan.Block}"].Value;
            }
            await uow.CompleteAsync();
        }

        if (blockedReason != null)
        {
            await FailUnfinishedAsync(args.RunId, blockedReason);
            return;
        }
        await _runner.RunForPeriodAsync(args.RunId, plan.From!.Value, plan.To!.Value, period!.DateFrom, period.DateTo, args.ApprovalsOnly);
    }

    private async Task TryFailUnfinishedAsync(Guid runId, Exception cause)
    {
        try
        {
            await FailUnfinishedAsync(runId, await _failures.DescribeAsync(cause, "企微考勤同步失败"));
        }
        catch (Exception writeFailure)
        {
            // 写失败原因本身失败时只记日志，不能盖住原来的异常；留下的记录由下次开始同步时作废
            Logger.LogError(writeFailure, "Could not record the failure of WeCom period sync {RunId}", runId);
        }
    }

    private async Task FailUnfinishedAsync(Guid runId, string reason)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true);
        var run = await _runs.FindAsync(runId);
        if (run is { Status: SyncRunStatus.Queued or SyncRunStatus.Running })
        {
            run.Fail(_clock.Now, reason);
            await _runs.UpdateAsync(run);
        }
        await uow.CompleteAsync();
    }
}
