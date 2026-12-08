using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using JcStack.Attendance.Settlement;
using Volo.Abp.DependencyInjection;

namespace JcStack.Attendance.Punch;

/// <summary>月报「没排班有打卡」天数：与排班异常页同一判定（<see cref="UnscheduledPunchFinder"/>），待处理与已核对不改的都算；
/// 排上班的天已是工作日、进了实际出勤，不再算。只是信息列，不影响出勤与旷工。</summary>
public class OffSchedulePunchDayCounter : ITransientDependency
{
    private readonly UnscheduledPunchFinder _finder;

    public OffSchedulePunchDayCounter(UnscheduledPunchFinder finder) => _finder = finder;

    /// <param name="employeeIds">只数这些人；为空数全部。</param>
    public virtual async Task<IReadOnlyDictionary<Guid, int>> CountAsync(AttendancePeriod period, IReadOnlyCollection<Guid>? employeeIds = null)
    {
        var dates = new List<DateOnly>();
        for (var d = period.DateFrom; d <= period.DateTo; d = d.AddDays(1)) dates.Add(d);
        var report = await _finder.FindAsync(dates, null, employeeIds, withDisplayNames: false);
        return report.Days.Where(d => d.NeedsCheck).GroupBy(d => d.EmployeeId).ToDictionary(g => g.Key, g => g.Count());
    }
}
