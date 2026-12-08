using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Settlement;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace JcStack.Attendance.Calculation;

/// <summary>按批入队的重算作业：批内逐员工各开一个事务性 UOW，单日错误进 FailedItems。
/// 单个员工处理失败不中断同批其余员工；批内有失败员工时整体重新抛出交给作业框架重试整批——
/// 重试时 <see cref="IRecalculationRunRepository.TryMarkEmployeeStartedAsync"/> 会跳过本批里已经成功过的员工，不会重复计入进度。</summary>
public class RecalculateEmployeesJob : AsyncBackgroundJob<RecalculateEmployeesArgs>, ITransientDependency
{
    private readonly IUnitOfWorkManager _uow;
    private readonly ICurrentTenant _currentTenant;
    private readonly IClock _clock;
    private readonly IGuidGenerator _guids;
    private readonly IRecalculationRunRepository _runs;
    private readonly AttendanceDayManager _dayManager;
    private readonly IAttendancePeriodRepository _periods;
    private readonly IBackgroundJobManager _jobs;

    public RecalculateEmployeesJob(IUnitOfWorkManager uow, ICurrentTenant currentTenant, IClock clock, IGuidGenerator guids, IRecalculationRunRepository runs, AttendanceDayManager dayManager,
        IAttendancePeriodRepository periods, IBackgroundJobManager jobs)
    {
        _uow = uow; _currentTenant = currentTenant; _clock = clock; _guids = guids; _runs = runs; _dayManager = dayManager;
        _periods = periods; _jobs = jobs;
    }

    public override async Task ExecuteAsync(RecalculateEmployeesArgs args)
    {
        using (_currentTenant.Change(args.TenantId))
        {
            List<Exception>? failures = null;
            foreach (var employeeId in args.EmployeeIds)
            {
                try
                {
                    await ProcessEmployeeAsync(args, employeeId);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "重算员工 {EmployeeId}（Run {RunId}）失败，继续处理批次内其余员工。", employeeId, args.RunId);
                    (failures ??= new List<Exception>()).Add(ex);
                }
            }

            if (failures is { Count: > 0 })
                throw new AggregateException($"批次内 {failures.Count}/{args.EmployeeIds.Count} 名员工重算失败。", failures);
        }
    }

    /// <summary>单员工事务：Run 已放弃则跳过 → 幂等标记 → 标记运行 → 核算 → 进度 → 完成判定与汇总、巡检入队 → 提交。
    /// 作业存储随所在 UOW 一起提交、提交后才可见，所以收尾入队不必等上一个事务先提交。</summary>
    private async Task ProcessEmployeeAsync(RecalculateEmployeesArgs args, Guid employeeId)
    {
        using var uow = _uow.Begin(requiresNew: true, isTransactional: true);
        // 放弃即作废：已排队但尚未轮到的员工不再写日结果，正在算的那一个算完为止
        if (await _runs.FindStatusAsync(args.RunId) == RecalculationRunStatus.Abandoned)
        {
            await uow.CompleteAsync();
            return;
        }

        var now = _clock.Now;
        if (!await _runs.TryMarkEmployeeStartedAsync(args.RunId, employeeId, now))
        {
            await uow.CompleteAsync();
            return;
        }

        await _runs.TryMarkRunningAsync(args.RunId, now);
        var result = await _dayManager.CalculateEmployeeAsync(employeeId, args.From, args.To, args.RunId);
        var items = result.FailedItems.Select(f => new RecalculationFailedItem(_guids.Create(), args.TenantId, args.RunId, f.EmployeeId, f.Date, f.ErrorCode, f.Message)).ToList();
        await _runs.AddProgressAsync(args.RunId, result.Succeeded, result.Failed, result.Skipped, items);
        if (await _runs.TryCompleteAsync(args.RunId, now))
        {
            var periodCodes = (await _periods.GetListAsync(args.From, args.To)).Select(p => p.Code).ToList();
            foreach (var code in periodCodes)
            {
                // 整个 Run 结束才汇总一次：逐批汇总既浪费又会让 HR 看到半截数字。
                // 重算区间可能只盖住周期的一部分，而汇总本来就按整周期算，并顺带清掉排班已消失的陈旧行，所以整期汇总而非逐人
                await _jobs.EnqueueAsync(new SummarizePeriodArgs(args.TenantId, code));
                await _jobs.EnqueueAsync(new InspectPeriodArgs(args.TenantId, code));
            }
        }

        await uow.CompleteAsync();
    }
}
