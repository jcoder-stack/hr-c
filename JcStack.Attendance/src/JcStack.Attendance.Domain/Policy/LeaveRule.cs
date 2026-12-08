using JcStack.Attendance.Calculation;

namespace JcStack.Attendance.Policy;

public sealed record LeaveRule(DurationPolicy Duration, LeaveDurationBasis Basis)
{
    /// <summary>假别没有配置 RequestPolicy 时的口径：原样计入、按排班工作日计；核算同时记 PolicyMissing 警告。</summary>
    public static readonly LeaveRule Unconfigured = new(DurationPolicy.None, LeaveDurationBasis.ScheduledWorkdays);
}
