using System;
using System.Collections.Generic;
using System.Linq;

namespace JcStack.Attendance.Directory;

/// <summary>员工某个自然月在不在花名册上、花名册写的考勤组原文。不存按月名单，借最后出现的花名册月份推断：
/// 只缺席一个月又回到花名册的人识别不出；原文只保留最新一版，更早月份拿不到。</summary>
public static class RosterPresence
{
    public static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>区间里已经开始、却还没导入花名册的月份（月首日）。花名册决定入职与离职，缺了它这些月的在职名单只是沿用上一份。
    /// 租户从没导过花名册（<paramref name="earliestRosterMonth"/> 为空）时不算缺；早于第一份花名册的月份也不算，那时还没有按月的名单。</summary>
    public static IReadOnlyList<DateOnly> MissingMonths(DateOnly from, DateOnly to, DateOnly today, DateOnly? earliestRosterMonth, IReadOnlyCollection<DateOnly> rosterMonths)
    {
        var missing = new List<DateOnly>();
        if (earliestRosterMonth is not { } earliest) return missing;
        var last = to < today ? to : today;
        for (var month = MonthOf(from); month <= last; month = month.AddMonths(1))
            if (month >= earliest && !rosterMonths.Contains(month)) missing.Add(month);
        return missing;
    }

    /// <summary>该月导入过花名册的前提下，员工是否在当月花名册上。</summary>
    public static bool IsOnRoster(Employee employee, DateOnly month)
        => employee.LastRosterMonth is { } last && last >= MonthOf(month);

    /// <summary>当月花名册写的考勤组原文；只有该月就是员工最后出现的花名册月份时才拿得到，否则为 null。</summary>
    public static string? RawGroupName(Employee employee, DateOnly month)
        => employee.LastRosterMonth == MonthOf(month) ? employee.RosterGroupName : null;
}
