using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Schedule;

/// <summary>配置变更或地平线滚动触发的异步重排作业：封账日与单日配置错误由 ScheduleManager.GenerateAsync 内部逐日跳过，作业整体只在基础设施故障时失败并交给作业框架重试。
/// 整段区间可能覆盖数百名员工，按 <see cref="AttendanceConsts.ScheduleRegenerationBatchSize"/> 分批、每批各自开一个事务性 UOW，
/// 避免一个变更跟踪器常驻整批实体、一个事务扛下所有行。</summary>
public class RegenerateScheduleJob : AsyncBackgroundJob<RegenerateScheduleArgs>, ITransientDependency
{
    private readonly IUnitOfWorkManager _uow;
    private readonly ICurrentTenant _currentTenant;
    private readonly ScheduleManager _scheduleManager;
    private readonly ScheduleHorizonManager _horizon;

    public RegenerateScheduleJob(IUnitOfWorkManager uow, ICurrentTenant currentTenant, ScheduleManager scheduleManager, ScheduleHorizonManager horizon)
    {
        _uow = uow; _currentTenant = currentTenant; _scheduleManager = scheduleManager; _horizon = horizon;
    }

    public override async Task ExecuteAsync(RegenerateScheduleArgs args)
    {
        using (_currentTenant.Change(args.TenantId))
        {
            var targets = args.EmployeeIds ?? await ResolveFullEmployeeSetAsync(args);

            int written = 0, changed = 0, skipped = 0;
            foreach (var batch in targets.Chunk(AttendanceConsts.ScheduleRegenerationBatchSize))
            {
                using var uow = _uow.Begin(requiresNew: true, isTransactional: true);
                var result = await _scheduleManager.GenerateAsync(batch, args.From, args.To);
                written += result.DaysWritten;
                changed += result.DaysChanged;
                skipped += result.DaysSkipped;
                await uow.CompleteAsync();
            }

            // 重排幂等，稳态下应为 0；持续非零说明地平线缺口判定在反复补同一段，需要跟进
            Logger.LogInformation("Schedule regeneration {From}..{To}: {Written} written, {Changed} changed.", args.From, args.To, written, changed);
            if (skipped > 0)
                Logger.LogInformation("Schedule regeneration {From}..{To} left {Skipped} employee-day(s) untouched (closed periods or per-day configuration errors).",
                    args.From, args.To, skipped);
        }
    }

    /// <summary>EmployeeIds 为空表示区间内全员；分批前必须先把候选人解析成一份定长列表，
    /// 默认组的取法要与 <see cref="ScheduleManager.LoadContextAsync"/> 内部一致，否则两边对「谁归默认组管」的判断会漂移。
    /// 只在解析候选人这一步开一个短事务，真正写库的事务在下面按批各自开。</summary>
    private async Task<List<Guid>> ResolveFullEmployeeSetAsync(RegenerateScheduleArgs args)
    {
        using var uow = _uow.Begin(requiresNew: true, isTransactional: true);
        var defaultGroupId = await _horizon.GetDefaultGroupIdAsync();
        var targets = await _horizon.GetScheduledEmployeeIdsAsync(args.From, args.To, defaultGroupId);
        await uow.CompleteAsync();
        return targets;
    }
}
