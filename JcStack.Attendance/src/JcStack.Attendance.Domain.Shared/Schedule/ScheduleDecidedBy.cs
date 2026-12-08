namespace JcStack.Attendance.Schedule;

public enum ScheduleDecidedBy
{
    EmployeeOverride = 0,
    GroupOverride = 1,
    HolidayCalendar = 2,
    Pattern = 3,
    MatchedByPunch = 4,
    MatchedByRequest = 5,
    MatchPending = 6,
    /// <summary>按打卡匹配的工作日有当天自己的卡，却没有能定班次的上班卡（只打了下班卡，或上班卡落在所有匹配时段之外）：按默认班次照常判，缺卡进异常。</summary>
    MatchedByDefault = 7
}
