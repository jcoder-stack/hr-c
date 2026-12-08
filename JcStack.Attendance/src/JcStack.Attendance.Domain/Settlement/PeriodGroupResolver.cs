using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

/// <summary>周期内一人可能换过组，而月报与导出每人只给一个组。</summary>
public static class PeriodGroupResolver
{
    /// <summary>逐日取当天真正生效的那条分配（与排班生成同一来源优先级），再取在 [<paramref name="from"/>, <paramref name="to"/>]
    /// 内生效天数最多的组；天数相同时按组名 Ordinal 定序，免得同一份数据两次读出不同的组。没有分配时返回 null。</summary>
    /// <remarks>名册分配常覆盖整月，而手工分配只盖其中几段；按分配区间直接累计天数，被手工分配压住的名册组会胜出，
    /// 显示的组就和当月排班实际走的组对不上。</remarks>
    public static Guid? DominantGroupId(IEnumerable<EmployeeAssignment> assignments, DateOnly from, DateOnly to, Func<Guid, string?> groupName)
    {
        var inRange = assignments.Where(a => a.Overlaps(from, to)).ToList();
        var days = new Dictionary<Guid, int>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            var effective = ScheduleGenerator.PickBySource(inRange.Where(a => a.IsActiveOn(date)).ToList());
            if (effective != null) days[effective.AttendanceGroupId] = days.GetValueOrDefault(effective.AttendanceGroupId) + 1;
        }

        return days
            .OrderByDescending(x => x.Value).ThenBy(x => groupName(x.Key), StringComparer.Ordinal)
            .Select(x => (Guid?)x.Key)
            .FirstOrDefault();
    }
}
