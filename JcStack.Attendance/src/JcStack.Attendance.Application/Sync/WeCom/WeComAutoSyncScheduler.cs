using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Settings;
using JcStack.Attendance.Settlement;
using JcStack.Attendance.Timing;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Settings;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Sync;

/// <summary>到了设置的时间点，就为当前租户还没封账的近期周期各排一次整期同步，走的是和【同步企微】按钮同一个作业。
/// 同一个时间点每个周期成功一次就不再排；失败的（含进程中断留下的）隔一段补跑，次数有上限，排满了等下一个时间点。
/// 排的时候不看有没有别的同步在跑——撞上了那次作业会自己记成失败，算一次失败，工作台上看得到。</summary>
public class WeComAutoSyncScheduler : ITransientDependency
{
    private readonly ISettingProvider _settings;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly IClock _clock;
    private readonly IAttendancePeriodRepository _periods;
    private readonly WeComPeriodSyncGate _gate;
    private readonly WeComAttendanceSyncRunner _runner;
    private readonly ISyncRunRepository _runs;
    private readonly IBackgroundJobManager _jobs;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IGuidGenerator _guidGenerator;
    private readonly ICurrentTenant _currentTenant;
    private readonly ILogger<WeComAutoSyncScheduler> _logger;

    public WeComAutoSyncScheduler(ISettingProvider settings, ITenantTimeZoneProvider tenantTimeZone, IClock clock, IAttendancePeriodRepository periods,
        WeComPeriodSyncGate gate, WeComAttendanceSyncRunner runner, ISyncRunRepository runs, IBackgroundJobManager jobs, IUnitOfWorkManager unitOfWorkManager, IGuidGenerator guidGenerator,
        ICurrentTenant currentTenant, ILogger<WeComAutoSyncScheduler> logger)
    {
        _settings = settings; _tenantTimeZone = tenantTimeZone; _clock = clock; _periods = periods; _gate = gate; _runner = runner; _runs = runs; _jobs = jobs;
        _unitOfWorkManager = unitOfWorkManager; _guidGenerator = guidGenerator; _currentTenant = currentTenant; _logger = logger;
    }

    /// <summary>返回这次排上队的周期编码；没到点、没配置时间点、这个时间点已经成功或还在跑、或补跑已到上限，都是空。</summary>
    public virtual async Task<IReadOnlyList<string>> QueueDueAsync()
    {
        var times = WeComAutoSyncSchedule.Parse(await _settings.GetOrNullAsync(AttendanceSettings.WeComAutoSyncTimes));
        if (times.Count == 0) return Array.Empty<string>();

        var tz = await _tenantTimeZone.GetAsync();
        var nowLocal = LocalTime.ToLocal(_clock.Now, tz);
        if (WeComAutoSyncSchedule.DueSlot(times, nowLocal) is not { } slotLocal) return Array.Empty<string>();
        var slotUtc = LocalTime.ToUtc(slotLocal, tz);
        var today = DateOnly.FromDateTime(nowLocal);

        // 进程中断留下的「运行中」不收尾的话，会被当成还在跑，这个时间点就永远补不上
        await _runner.FailAbandonedRunsIfIdleAsync();

        var queued = new List<WeComPeriodSyncArgs>();
        using (var uow = _unitOfWorkManager.Begin(requiresNew: true))
        {
            // 当月，加上还没封账的上个月：月初的补卡和审批常常落在上个月
            var previousMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
            foreach (var period in (await _periods.GetListAsync(previousMonth, today)).Where(p => !p.IsClosed))
            {
                if ((await _gate.EvaluateAsync(period)).Block != PeriodSyncBlock.None) continue;
                var attempts = (await _runs.GetScheduledForPeriodSinceAsync(period.Code, slotUtc)).Select(r => (r.Status, r.FinishedAtUtc)).ToList();
                if (!WeComAutoSyncSchedule.ShouldQueue(attempts, _clock.Now)) continue;
                var runId = _guidGenerator.Create();
                await _runs.InsertAsync(SyncRun.CreateQueued(runId, _currentTenant.Id, period.Code, null, _clock.Now, SyncTrigger.Scheduled));
                queued.Add(new WeComPeriodSyncArgs(_currentTenant.Id, runId, period.Code, WeComAutoSyncSchedule.SyncsApprovalsOnly(period.DateTo, today)));
            }
            await uow.CompleteAsync();
        }

        // 记录提交之后再入队，作业不会先于记录开跑；入队失败留下的排队记录由下次开始同步时作废
        foreach (var args in queued)
        {
            await _jobs.EnqueueAsync(args);
            _logger.LogInformation("Queued the scheduled WeCom sync of period {PeriodCode} for the {Slot} slot.", args.PeriodCode, slotLocal.ToString("HH:mm"));
        }
        return queued.Select(a => a.PeriodCode).ToList();
    }
}
