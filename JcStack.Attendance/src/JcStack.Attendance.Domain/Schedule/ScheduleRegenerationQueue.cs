using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace JcStack.Attendance.Schedule;

/// <summary>按作业名读取排队中的重排作业，反序列化参数后比对区间与租户。</summary>
public class ScheduleRegenerationQueue : IScheduleRegenerationQueue, ITransientDependency
{
    private static readonly string ReconcileJobName = BackgroundJobNameAttribute.GetName<ReconcileAssignmentRulesArgs>();
    private static readonly string RegenerationJobName = BackgroundJobNameAttribute.GetName<RegenerateScheduleArgs>();
    private static readonly string EmploymentChangeJobName = BackgroundJobNameAttribute.GetName<ApplyEmploymentChangeArgs>();

    private readonly IPendingJobReader _pendingJobReader;
    private readonly IBackgroundJobSerializer _serializer;
    private readonly ICurrentTenant _currentTenant;
    private readonly ILogger<ScheduleRegenerationQueue> _logger;

    public ScheduleRegenerationQueue(IPendingJobReader pendingJobReader, IBackgroundJobSerializer serializer,
        ICurrentTenant currentTenant, ILogger<ScheduleRegenerationQueue> logger)
    {
        _pendingJobReader = pendingJobReader;
        _serializer = serializer;
        _currentTenant = currentTenant;
        _logger = logger;
    }

    public async Task<bool> HasPendingOverlappingAsync(DateOnly from, DateOnly to)
    {
        foreach (var pending in await GetPendingAsync<RegenerateScheduleArgs>(RegenerationJobName))
        {
            if (pending.TenantId != _currentTenant.Id) continue;
            if (pending.From <= to && from <= pending.To) return true;
        }
        // 入离职日期变更的收尾作业同样会重排，封账前必须一并挡住，否则那个月会一直停在登记离职日期之前的排班上
        foreach (var pending in await GetPendingAsync<ApplyEmploymentChangeArgs>(EmploymentChangeJobName))
        {
            if (pending.TenantId != _currentTenant.Id) continue;
            if (pending.From <= to && from <= pending.To) return true;
        }
        return false;
    }

    public async Task<bool> HasPendingEquivalentAsync(RegenerateScheduleArgs args)
    {
        foreach (var pending in await GetPendingAsync<RegenerateScheduleArgs>(RegenerationJobName))
        {
            if (pending.TenantId != args.TenantId) continue;
            if (pending.From != args.From || pending.To != args.To) continue;
            if (IsSameEmployeeSet(pending.EmployeeIds, args.EmployeeIds)) return true;
        }
        return false;
    }

    public async Task<bool> HasPendingAssignmentFollowUpAsync()
        => (await GetPendingAsync<ReconcileAssignmentRulesArgs>(ReconcileJobName)).Any(p => p.TenantId == _currentTenant.Id)
           || (await GetPendingAsync<RegenerateScheduleArgs>(RegenerationJobName)).Any(p => p.TenantId == _currentTenant.Id)
           || (await GetPendingAsync<ApplyEmploymentChangeArgs>(EmploymentChangeJobName)).Any(p => p.TenantId == _currentTenant.Id);

    /// <summary>入队顺序与重复元素都不影响「要重排哪些人」，但空名单代表「按分配自行筛选全员」，
    /// 与任何具名名单都不是同一件事——名单会随分配变化，当下相同不代表执行时相同。</summary>
    private static bool IsSameEmployeeSet(List<Guid>? left, List<Guid>? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return left.ToHashSet().SetEquals(right);
    }

    private async Task<List<TArgs>> GetPendingAsync<TArgs>(string jobName)
    {
        var pending = new List<TArgs>();
        foreach (var job in await _pendingJobReader.GetWaitingAsync(jobName))
        {
            try
            {
                pending.Add((TArgs)_serializer.Deserialize(job.JobArgs, typeof(TArgs)));
            }
            catch (Exception ex)
            {
                // 一条写坏的作业行不该让封账永远做不了；跳过并留痕，坏行由运维处理
                _logger.LogWarning(ex, "无法反序列化排队中的排班重排作业 {JobId}，跳过该作业", job.Id);
            }
        }
        return pending;
    }
}
