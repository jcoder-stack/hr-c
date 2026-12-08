using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Settlement;

/// <param name="Name">班次名或日历名；考勤组规则变化、公司日历没标的法定放假为空。</param>
/// <param name="ShiftId">只有班次规则变化有。</param>
public sealed record IssueTrendMarker(DateOnly Date, IssueTrendMarkerKind Kind, Guid AttendanceGroupId, string? Name, Guid? ShiftId = null);

/// <summary>异常分析的日期标记：哪个组、哪个班次的新规则从哪天起用，哪天是调休上班或放假。只列出事实，不判断与异常有没有关系。</summary>
public static class IssueTrendMarkers
{
    /// <param name="calendars">年 → 日历编码 → 生效的日历。</param>
    /// <param name="defaultCalendars">年 → 默认日历；组没指定日历时用它，与排班生成同一口径。</param>
    /// <param name="statutoryRestDays">法定安排里放假的日子；没有适用的法定安排时为空集合，即不提示。</param>
    public static List<IssueTrendMarker> Build(IReadOnlyCollection<AttendanceGroup> groups, IReadOnlyDictionary<Guid, Shift> shifts,
        IReadOnlyDictionary<int, IReadOnlyDictionary<string, HolidayCalendar>> calendars, IReadOnlyDictionary<int, HolidayCalendar?> defaultCalendars,
        IReadOnlySet<DateOnly> statutoryRestDays, DateOnly from, DateOnly to)
    {
        var markers = new List<IssueTrendMarker>();
        foreach (var group in groups)
        {
            foreach (var (effective, _) in group.Timeline())
                if (effective is { } d && d >= from && d <= to)
                    markers.Add(new IssueTrendMarker(d, IssueTrendMarkerKind.GroupRules, group.Id, null));

            foreach (var shiftId in group.ReferencedShiftIds)
            {
                if (!shifts.TryGetValue(shiftId, out var shift)) continue;
                foreach (var (effective, _) in shift.Timeline())
                    if (effective is { } d && d >= from && d <= to)
                        markers.Add(new IssueTrendMarker(d, IssueTrendMarkerKind.ShiftRules, group.Id, shift.Name, shiftId));
            }

            for (var d = from; d <= to; d = d.AddDays(1))
            {
                var code = group.AsOf(d).HolidayCalendarCode;
                var calendar = code != null
                    ? calendars.GetValueOrDefault(d.Year)?.GetValueOrDefault(code)
                    : defaultCalendars.GetValueOrDefault(d.Year);
                var entry = calendar?.FindEntry(d);
                if (entry == null)
                {
                    if (statutoryRestDays.Contains(d)) markers.Add(new IssueTrendMarker(d, IssueTrendMarkerKind.StatutoryRestNotInCalendar, group.Id, null));
                    continue;
                }
                var kind = entry.Type == HolidayEntryType.WorkdayCompensation ? IssueTrendMarkerKind.MakeupWorkday : IssueTrendMarkerKind.Holiday;
                markers.Add(new IssueTrendMarker(d, kind, group.Id, calendar!.Name));
            }
        }
        return markers.Distinct().OrderBy(m => m.Date).ThenBy(m => m.Kind).ToList();
    }
}
