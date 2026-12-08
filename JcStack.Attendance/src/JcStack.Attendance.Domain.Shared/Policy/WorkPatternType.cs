namespace JcStack.Attendance.Policy;

public enum WorkPatternType
{
    Weekly = 0,
    AlternatingWeekly = 1,
    Cycle = 2,
    /// <summary>按周在多个班次之间轮换：每 N 周换到序列的下一个班次。</summary>
    Rotation = 3
}
