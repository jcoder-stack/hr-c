using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Timing;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Schedule;

/// <summary>配置变更后把受影响员工的排班重排入队。逐人分配与部门规则两条写入路径共用同一套区间口径，
/// 否则规则路径改出来的分配会停留在旧排班上。</summary>
public class ScheduleRegenerationRequester : DomainService
{
    private readonly IBackgroundJobManager _jobs;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly ScheduleHorizonManager _scheduleHorizon;

    public ScheduleRegenerationRequester(IBackgroundJobManager jobs, ITenantTimeZoneProvider tenantTimeZone, ScheduleHorizonManager scheduleHorizon)
    {
        _jobs = jobs;
        _tenantTimeZone = tenantTimeZone;
        _scheduleHorizon = scheduleHorizon;
    }

    /// <summary>ExpiryDate 为空代表「无限期」，视为比任何具体日期都晚。改配置时新旧区间的并集要取到这个上界。</summary>
    public static DateOnly? LaterOrNull(DateOnly? a, DateOnly? b)
    {
        if (!a.HasValue || !b.HasValue) return null;
        return a.Value > b.Value ? a : b;
    }

    /// <summary>区间取受影响分配的生效日到（失效日 ?? 重排上界）；生效日回溯到过去也要重排那段历史，
    /// 只按 GenerateAsync 的区间上限限长而不砍成今天起。</summary>
    public virtual async Task RequestAsync(IReadOnlyList<Guid> employeeIds, DateOnly effectiveDate, DateOnly? expiryDate)
    {
        // 空名单在重排作业里代表「区间内全员」，与「没人受影响」是两回事，必须在入队前挡掉
        if (employeeIds.Count == 0) return;

        var today = LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
        var end = await _scheduleHorizon.GetRegenerationEndAsync(today);

        var to = expiryDate.HasValue && expiryDate.Value < end ? expiryDate.Value : end;
        var from = effectiveDate > to.AddDays(-AttendanceConsts.MaxScheduleRangeDays) ? effectiveDate : to.AddDays(-AttendanceConsts.MaxScheduleRangeDays);
        if (from > to) return;

        await _jobs.EnqueueAsync(new RegenerateScheduleArgs(CurrentTenant.Id, employeeIds.ToList(), from, to));
    }
}
