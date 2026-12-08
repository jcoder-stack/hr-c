using System;
using JcStack.Attendance.Punch;

namespace JcStack.Attendance.Calculation;

/// <summary>归段/判定前把打卡时间截断到整分钟，与企微按分钟记录口径一致，避免秒级误差被四舍五入成迟到/早退分钟。</summary>
public readonly record struct NormalizedPunch(Guid Id, DateTime PunchTimeUtc)
{
    public static NormalizedPunch From(PunchRecord p) => new(p.Id, Truncate(p.PunchTimeUtc));

    private static DateTime Truncate(DateTime v) => new(v.Year, v.Month, v.Day, v.Hour, v.Minute, 0, v.Kind);
}
