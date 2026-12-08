namespace JcStack.Attendance.Settlement;

/// <summary>企微月报一格与系统的比对结果。</summary>
public enum WeComReconcileCellStatus
{
    Agree = 0,
    Differ = 1,
    /// <summary>这个人的核算方式不算这一列（人工核算全不比，全勤推定不比打卡类列）。</summary>
    NotComparedSettlement = 2,
    /// <summary>企微这一格不是数字。</summary>
    Unreadable = 3
}
