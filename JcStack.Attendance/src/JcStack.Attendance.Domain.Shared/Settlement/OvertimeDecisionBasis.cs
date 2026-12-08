namespace JcStack.Attendance.Settlement;

/// <summary>HR 核对一天加班时以哪个数为准。</summary>
public enum OvertimeDecisionBasis
{
    System = 0,
    Application = 1,
    Manual = 2,
    /// <summary>以文员表的加班行为准；定下时记下当时折出的分钟。</summary>
    Clerk = 3
}
