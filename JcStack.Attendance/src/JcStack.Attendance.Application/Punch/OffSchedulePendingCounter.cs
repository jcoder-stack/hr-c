using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Schedule;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Punch;

/// <summary>各人待处理的「没排班有打卡」天数：与排班异常页同一判定，标过已核对不改且打卡没变的天不算。</summary>
public class OffSchedulePendingCounter : ITransientDependency
{
    private readonly UnscheduledPunchFinder _finder;
    private readonly OffScheduleReviewPresenter _reviews;

    public OffSchedulePendingCounter(UnscheduledPunchFinder finder, OffScheduleReviewPresenter reviews)
    {
        _finder = finder; _reviews = reviews;
    }

    /// <param name="employeeIds">只数这些人；null 数全部，空集合直接返回空。</param>
    /// <param name="attendanceGroupIds">按当天排班行所在的组筛，与排班异常页一致；null 不筛。</param>
    public virtual async Task<IReadOnlyDictionary<Guid, int>> CountAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? employeeIds, IReadOnlyCollection<Guid>? attendanceGroupIds)
    {
        if (employeeIds is { Count: 0 } || to < from) return new Dictionary<Guid, int>();
        var dates = new List<DateOnly>();
        for (var d = from; d <= to; d = d.AddDays(1)) dates.Add(d);
        var days = (await _finder.FindAsync(dates, null, employeeIds, withDisplayNames: false)).Days
            .Where(d => d.NeedsCheck && (attendanceGroupIds == null || (d.Schedule?.AttendanceGroupId is { } g && attendanceGroupIds.Contains(g))))
            .ToList();
        var reviewed = await _reviews.CurrentAsync(days);
        return days.Where(d => !reviewed.ContainsKey((d.EmployeeId, d.Date)))
            .GroupBy(d => d.EmployeeId).ToDictionary(g => g.Key, g => g.Count());
    }
}
