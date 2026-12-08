using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Schedule;
using JcStack.Attendance.Timing;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Import;

/// <summary>一份排班表批次涉及的人与日期；<see cref="To"/> 为空表示批次里有无止期的分配。</summary>
public sealed record ScheduleBatchScope(IReadOnlyList<Guid> EmployeeIds, DateOnly From, DateOnly? To)
{
    /// <summary>
    /// 要重算的日子：今天之后还没到核算的时候，到日子会照新排班算，不必现在入队；无止期的分配算到今天。
    /// 往前最多回溯排班生成允许的天数。全在今天之后时返回 null。
    /// </summary>
    public (DateOnly From, DateOnly To)? RecalculationRange(DateOnly today)
    {
        var to = To is { } t && t < today ? t : today;
        var earliest = to.AddDays(-AttendanceConsts.MaxScheduleRangeDays);
        var from = From > earliest ? From : earliest;
        return from > to ? null : (from, to);
    }
}

/// <summary>排班表逐个导入、撤回之后跟着重算涉及的人：与批量补卡一样逐人入队，封账的天由核算自己跳过，重算完逐人汇总。</summary>
public class ScheduleBatchRecalculator : DomainService
{
    private readonly IEmployeeAssignmentRepository _assignments;
    private readonly IScheduleOverrideRepository _overrides;
    private readonly IBackgroundJobManager _jobs;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;

    public ScheduleBatchRecalculator(IEmployeeAssignmentRepository assignments, IScheduleOverrideRepository overrides, IBackgroundJobManager jobs, ITenantTimeZoneProvider tenantTimeZone)
    {
        _assignments = assignments; _overrides = overrides; _jobs = jobs; _tenantTimeZone = tenantTimeZone;
    }

    /// <summary>撤回会删掉批次的分配与覆盖，要在撤回之前取。</summary>
    public virtual async Task<ScheduleBatchScope?> FindScopeAsync(Guid batchId)
    {
        var assignments = await _assignments.GetListByBatchAsync(batchId);
        var overrides = (await _overrides.GetListByBatchAsync(batchId)).Where(o => o.Scope == ScheduleOverrideScope.Employee).ToList();
        var employeeIds = assignments.Select(a => a.EmployeeId).Concat(overrides.Select(o => o.TargetId)).Distinct().ToList();
        if (employeeIds.Count == 0) return null;

        var from = assignments.Select(a => a.EffectiveDate).Concat(overrides.Select(o => o.Date)).Min();
        var to = assignments.Any(a => a.ExpiryDate == null)
            ? (DateOnly?)null
            : assignments.Select(a => a.ExpiryDate!.Value).Concat(overrides.Select(o => o.Date)).Max();
        return new ScheduleBatchScope(employeeIds, from, to);
    }

    /// <returns>入队重算的人数；日子全在今天之后时为 0。</returns>
    public virtual async Task<int> RequestAsync(ScheduleBatchScope scope)
    {
        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        if (scope.RecalculationRange(today) is not { } range) return 0;
        foreach (var employeeId in scope.EmployeeIds)
            await _jobs.EnqueueAsync(new RecalculateAfterCorrectionArgs(CurrentTenant.Id, employeeId, range.From, range.To));
        return scope.EmployeeIds.Count;
    }
}
