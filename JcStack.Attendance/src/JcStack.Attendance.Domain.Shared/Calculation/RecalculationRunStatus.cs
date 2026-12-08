namespace JcStack.Attendance.Calculation;

public enum RecalculationRunStatus
{
    Queued = 0,
    Running = 1,
    Completed = 2,
    CompletedWithErrors = 3,
    Abandoned = 4
}
