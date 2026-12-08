namespace JcStack.Attendance.OvertimeMachine;

public enum OvertimeMachineIssue
{
    None = 0,
    NoSchedule = 1,
    NoRule = 2,
    NotEmployed = 3,
    SinglePunchOnRestDay = 4,
    OnlyBeforeStart = 5
}
