namespace JcStack.Attendance.Schedule;

public enum ScheduleOverrideKind
{
    ScheduledWorkday = 0,
    RestDay = 1,
    /// <summary>调休（算出勤）：这天不上班，但计入应出勤与总出勤。</summary>
    PaidRestDay = 2
}
