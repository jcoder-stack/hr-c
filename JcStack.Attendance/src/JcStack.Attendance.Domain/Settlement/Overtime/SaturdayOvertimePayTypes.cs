using System;
using System.Collections.Generic;
using System.Linq;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Settlement;

/// <summary>设置里「周六出勤工时记加班的计薪方式」的读写：逗号分隔的 <see cref="PayType"/> 名称。</summary>
public static class SaturdayOvertimePayTypes
{
    public static IReadOnlySet<PayType> Parse(string? value)
        => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => Enum.Parse<PayType>(name, ignoreCase: true)).ToHashSet();

    public static string Serialize(IEnumerable<PayType> types) => string.Join(",", types.Distinct().OrderBy(t => t));
}
