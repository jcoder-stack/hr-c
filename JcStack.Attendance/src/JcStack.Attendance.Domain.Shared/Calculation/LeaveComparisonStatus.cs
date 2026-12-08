namespace JcStack.Attendance.Calculation;

/// <summary>没选过、或选过但企微之后改了时长的单是待确认；选择仍适用的是已确认。</summary>
public enum LeaveComparisonStatus
{
    Pending = 0,
    Decided = 1
}
