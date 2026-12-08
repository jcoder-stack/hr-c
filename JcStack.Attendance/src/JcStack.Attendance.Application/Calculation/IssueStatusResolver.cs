using System;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Calculation;

public static class IssueStatusResolver
{
    /// <summary>补卡截止取「排班窗口结束 + 组补卡时限」与「补卡核算截止」两者中较早者；无排班行时前者按该日 UTC 次日零点兜底。
    /// 两条截止都没配即不限制补卡时间，异常一直是 Open——限制由业务方设定，系统不预设。
    /// <paramref name="group"/> 须是这天有效的那一版（<see cref="AttendanceGroup.AsOf"/>）：补卡时限按当天的规则算。</summary>
    public static (DateTime Deadline, IssueStatus Status) Resolve(AttendanceDay day, EmployeeDaySchedule? schedule, AttendanceGroup? group, DateTime? acceptanceCutoffUtc, DateTime nowUtc)
    {
        var windowEnd = schedule?.WindowEndUtc ?? day.Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(1);
        var groupDeadline = group?.MakeupDeadlineHours is { } hours ? windowEnd.AddHours(hours) : (DateTime?)null;
        var deadline = Min(groupDeadline, acceptanceCutoffUtc) ?? DateTime.MaxValue;
        return (deadline, deadline > nowUtc ? IssueStatus.Open : IssueStatus.Expired);
    }

    private static DateTime? Min(DateTime? a, DateTime? b)
    {
        if (a == null) return b;
        if (b == null) return a;
        return a < b ? a : b;
    }
}
