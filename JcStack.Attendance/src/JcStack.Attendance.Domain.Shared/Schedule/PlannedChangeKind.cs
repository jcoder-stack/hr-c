namespace JcStack.Attendance.Schedule;

/// <summary>规则对账计划里一条变更的动作。</summary>
public enum PlannedChangeKind
{
    Create = 0,
    UpdateExpiry = 1,
    Close = 2,
    Delete = 3
}
