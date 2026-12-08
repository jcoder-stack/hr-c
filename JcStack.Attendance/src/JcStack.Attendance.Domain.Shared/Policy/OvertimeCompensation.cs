namespace JcStack.Attendance.Policy;

public enum OvertimeCompensation
{
    Pay = 0,
    CompTime = 1,
    /// <summary>不计入加班，加班时数只作奖金评定依据（勤奋奖 / 攻坚奖评定的组）。</summary>
    NotCounted = 2
}
