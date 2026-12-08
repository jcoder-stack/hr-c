using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Schedule;

public static class HolidayLabel
{
    /// <summary>同一天各人排班所用日历条目的描述：去空后只有一个不同的名字才返回它，各人对应的节日不同时不挑其中一个。</summary>
    public static string? Resolve(IEnumerable<string?> names)
    {
        var distinct = names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).Take(2).ToList();
        return distinct.Count == 1 ? distinct[0] : null;
    }
}
