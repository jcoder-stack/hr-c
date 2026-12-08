namespace JcStack.Attendance.Calculation;

/// <summary>假勤对比按单据是否落在一天内分开：一天内的 HR 可选企微或系统，跨天的按系统算、只能确认。</summary>
public enum LeaveComparisonTab
{
    SingleDay = 0,
    CrossDay = 1
}
