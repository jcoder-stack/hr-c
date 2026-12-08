namespace JcStack.Attendance.Settlement;

/// <summary>集中的异常当天在系统里查得到的事实，只陈述，不说明是不是原因。</summary>
public enum IssueFactKind
{
    /// <summary>缺同样几张卡的人数最多的一组；各缺各的就没有这条。</summary>
    MissingPunches = 0,
    /// <summary>法定安排是放假，该组用的日历没有标。</summary>
    StatutoryRestNotInCalendar = 1,
    MakeupWorkday = 2,
    CalendarHoliday = 3,
    GroupRulesEffective = 4,
    ShiftRulesEffective = 5,
    PunchCount = 6,
    EmployeeOverride = 7,
    GroupOverride = 8,
    MatchedByDefault = 9,
    NoRequest = 10,
    HasRequest = 11,
    PendingRequest = 12,
    /// <summary>旷工的人里企微日报没有这一天、且还没处理的人数。</summary>
    WeComNoRecord = 13
}
