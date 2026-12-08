using System;

namespace JcStack.Attendance.Policy;

[Serializable]
public class ShiftRestBreakDto
{
    /// <summary>休息起止，相对当日 00:00，超过 24 小时表示次日。</summary>
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }
}
