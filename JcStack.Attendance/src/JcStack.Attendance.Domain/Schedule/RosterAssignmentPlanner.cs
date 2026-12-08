using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Schedule;

/// <summary>一人一月的花名册分配：只改写导入月份那一个月，其他月份原样保留，所以补导历史月份不会波及已导的月份。</summary>
public static class RosterAssignmentPlanner
{
    /// <param name="laterMonthsImported">是否已导入过比 <paramref name="month"/> 更晚的花名册。没有时，当月之后的部分只是上一段开放区间的延续，
    /// 要让位给本月的考勤组；有时，那些是真导过的月份，原样保留。</param>
    public static IReadOnlyList<AssignmentSegment> Apply(IReadOnlyList<AssignmentSegment> existing, DateOnly month, Guid? groupId, DateOnly hireDate, DateOnly? leaveDate,
        bool laterMonthsImported)
    {
        var monthStart = new DateOnly(month.Year, month.Month, 1);
        var monthEnd = monthStart.AddMonths(1).AddDays(-1);
        var result = new List<AssignmentSegment>();

        foreach (var s in existing.OrderBy(s => s.From))
        {
            var to = s.To ?? DateOnly.MaxValue;
            if (to < monthStart) { result.Add(s); continue; }
            if (s.From > monthEnd) { if (laterMonthsImported) result.Add(s); continue; }
            var keptBefore = s.From < monthStart;
            if (keptBefore) result.Add(s with { To = monthStart.AddDays(-1) });
            if (to > monthEnd && laterMonthsImported)
                // 一段跨过本月被挖成两截：前一截沿用原行，后一截另建；前面没有保留的截就把原行让给后一截
                result.Add(new AssignmentSegment(keptBefore ? null : s.AssignmentId, s.GroupId, monthEnd.AddDays(1), s.To));
        }

        if (groupId is { } group)
        {
            var from = hireDate > monthStart ? hireDate : monthStart;
            DateOnly? end = laterMonthsImported ? monthEnd : null;
            if (leaveDate is { } leave) end = end is { } e && e < leave ? e : leave;
            if (from <= monthEnd && (end == null || from <= end)) result.Add(new AssignmentSegment(null, group, from, end));
        }

        return AssignmentSegments.Merge(result.OrderBy(s => s.From).ToList());
    }
}
