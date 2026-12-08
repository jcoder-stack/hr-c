using System;
using JcStack.Attendance.Correction;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class DecideLeaveComparisonInput
{
    public LeaveDurationSide Side { get; set; }
    /// <summary>选填；不填按所选一边自动写理由。</summary>
    public string? Remark { get; set; }
}
