namespace JcStack.Attendance.Schedule;

public enum DayKind
{
    ScheduledWorkday = 0,
    RestDay = 1,
    PublicHoliday = 2,
    CompanyHoliday = 3,
    CompensatoryRest = 4,
    /// <summary>调休（算出勤）：这天不上班，但计入应出勤与总出勤。只由人在例外排班里指定。</summary>
    PaidRestDay = 5
}
