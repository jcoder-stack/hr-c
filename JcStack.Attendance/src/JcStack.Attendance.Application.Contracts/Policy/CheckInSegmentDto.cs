using System;

namespace JcStack.Attendance.Policy;

[Serializable]
public class CheckInSegmentDto
{
    public int Index { get; set; }
    public TimeSpan Start { get; set; }
    public TimeSpan End { get; set; }
}
