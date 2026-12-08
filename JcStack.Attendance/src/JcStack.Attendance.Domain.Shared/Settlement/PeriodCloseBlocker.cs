namespace JcStack.Attendance.Settlement;

public enum PeriodCloseBlocker
{
    AlreadyClosed = 0,
    NotEnded = 1,
    RecalculationRunning = 2,
    RegenerationPending = 3,
    /// <summary>周期经过的某个月还没有导入花名册，入职与离职没有定下来。</summary>
    RosterMissing = 4
}
