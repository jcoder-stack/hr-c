using System;
using Volo.Abp;

namespace JcStack.Attendance.Policy;

/// <summary>法定放假安排年度自动拉取的运维参数，宿主配置节 <c>StatutoryHolidays:AutoFetch</c>。
/// 只决定什么时候向外部数据源请求，不改变任何考勤口径；默认值的出处见 README「后台任务」。</summary>
public class StatutoryHolidayAutoFetchOptions
{
    /// <summary>国务院通常 11–12 月发文。</summary>
    public int WindowStartMonth { get; set; } = 11;
    public int WindowStartDay { get; set; } = 1;
    /// <summary>窗口延到次年 1 月，补救 12 月底才发文或前几次失败的情形。</summary>
    public int WindowEndMonth { get; set; } = 1;
    public int WindowEndDay { get; set; } = 31;
    /// <summary>两次请求之间至少隔几天；免费数据源有限流与封禁规则。</summary>
    public int IntervalDays { get; set; } = 14;

    /// <summary>今天落在窗口内时返回要拉的年份，否则 null。目标年是窗口开始那一年的下一年：
    /// 跨年窗口在开始那一段拉下一年，跨过元旦之后的那一段拉当年。</summary>
    public int? TargetYearOf(DateOnly today)
    {
        var day = Key(today.Month, today.Day);
        var start = Key(WindowStartMonth, WindowStartDay);
        var end = Key(WindowEndMonth, WindowEndDay);
        if (start <= end) return day >= start && day <= end ? today.Year + 1 : null;
        if (day >= start) return today.Year + 1;
        if (day <= end) return today.Year;
        return null;
    }

    public void Validate()
    {
        Check.Range(WindowStartMonth, nameof(WindowStartMonth), 1, 12);
        Check.Range(WindowEndMonth, nameof(WindowEndMonth), 1, 12);
        // 按闰年校验：2 月 29 日作为窗口边界是合法的，平年时 2 月 28 日照样落在窗口内
        Check.Range(WindowStartDay, nameof(WindowStartDay), 1, DateTime.DaysInMonth(2000, WindowStartMonth));
        Check.Range(WindowEndDay, nameof(WindowEndDay), 1, DateTime.DaysInMonth(2000, WindowEndMonth));
        Check.Range(IntervalDays, nameof(IntervalDays), 1, 366);
    }

    private static int Key(int month, int day) => month * 100 + day;
}
