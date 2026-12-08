namespace JcStack.Attendance.Settlement;

public enum CalculatedReason
{
    Calculated = 0,
    NotEnded = 1,
    Closed = 2,
    Failed = 3,
    NotCalculated = 4,
    /// <summary>打卡数据只导到更早的日子，这天没有打卡可比，不核算。</summary>
    NoPunchData = 5
}
