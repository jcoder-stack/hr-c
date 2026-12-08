using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Timing;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Domain.Services;

namespace JcStack.Attendance.Schedule;

/// <summary>一名员工任职区间改动前后的样子。</summary>
public sealed record EmploymentChange(Guid EmployeeId, IReadOnlyList<EmploymentSpan> Before, IReadOnlyList<EmploymentSpan> After)
{
    /// <summary>先快照、再执行 <paramref name="change"/>、再快照；快照是不可变值对象的列表，之后再改员工也不影响它。
    /// 覆盖以实际在职为准，含存量离职无日期。</summary>
    public static EmploymentChange Capture(Employee employee, Action<Employee> change)
    {
        var before = employee.ActiveSpans.ToList();
        change(employee);
        return new EmploymentChange(employee.Id, before, employee.ActiveSpans.ToList());
    }
}

/// <summary>排班变动涉及已过去的日子时的重排、重算、汇总入队：入离职日期变更，以及规则日期对账补回漏跑日子的分配。
/// 员工页逐人改、花名册导入整批改与规则对账共用同一套区间口径，否则各条写入路径算出的重排范围会不一致。</summary>
public class EmploymentChangeRescheduler : DomainService
{
    private readonly IBackgroundJobManager _jobs;
    private readonly ITenantTimeZoneProvider _tenantTimeZone;
    private readonly ScheduleHorizonManager _scheduleHorizon;

    public EmploymentChangeRescheduler(IBackgroundJobManager jobs, ITenantTimeZoneProvider tenantTimeZone, ScheduleHorizonManager scheduleHorizon)
    {
        _jobs = jobs;
        _tenantTimeZone = tenantTimeZone;
        _scheduleHorizon = scheduleHorizon;
    }

    /// <summary>区间下界 = 新旧任职区间覆盖情况不同的最早一天与今天两者较早的那天；覆盖完全相同的改动不入队。
    /// 多名员工合成一个作业，区间取各自下界的最小值。</summary>
    public virtual async Task RequestAsync(IReadOnlyList<EmploymentChange> changes)
    {
        var today = await GetTodayAsync();
        var bounds = changes.Select(c => (c.EmployeeId, From: EarliestAffected(c, today))).Where(x => x.From.HasValue).ToList();
        if (bounds.Count == 0) return;
        await RequestFromAsync(bounds.Select(x => x.EmployeeId).ToList(), bounds.Min(x => x.From!.Value));
    }

    /// <summary>覆盖完全相同返回 null；否则取最早不同日与今天两者较早的那天——只改将来的，也要从今天起重排掉已经生成的排班。</summary>
    public static DateOnly? EarliestAffected(EmploymentChange change, DateOnly today)
        => EmploymentSpan.FirstDifference(change.Before, change.After) is { } first ? (first < today ? first : today) : null;

    /// <summary>这批员工从 <paramref name="earliest"/> 起的排班变了、其中有已经过去的日子：与入离职变更走同一个作业重排、重算、刷汇总，
    /// 只重排的话过去那几天有排班却没有日结果，巡检与月报看不到它们。</summary>
    public virtual async Task RequestFromAsync(IReadOnlyList<Guid> employeeIds, DateOnly earliest)
    {
        if (employeeIds.Count == 0) return;
        var window = await GetAffectedWindowAsync(earliest);
        if (window == null) return;

        await _jobs.EnqueueAsync(new ApplyEmploymentChangeArgs(CurrentTenant.Id, employeeIds.Distinct().ToList(), window.Value.From, window.Value.To));
    }

    /// <summary>作业真正会改到的那段日期：上界取重排上界，下界钳到不早于上界减最大生成跨度；整段落在上界之后返回 null。
    /// 提交前的预览与入队共用它——各算各的区间，预览数出来的天数就与作业改动的天数对不上。</summary>
    public virtual async Task<(DateOnly From, DateOnly To)?> GetAffectedWindowAsync(DateOnly earliest)
    {
        var to = await _scheduleHorizon.GetRegenerationEndAsync(await GetTodayAsync());
        var minFrom = to.AddDays(-AttendanceConsts.MaxScheduleRangeDays);
        var from = earliest < minFrom ? minFrom : earliest;
        return from > to ? null : (from, to);
    }

    private async Task<DateOnly> GetTodayAsync() => LocalTime.ToLocalDate(Clock.Now, await _tenantTimeZone.GetAsync());
}
