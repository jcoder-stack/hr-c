using System;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class SummarizeResultDto
{
    public int Employees { get; set; }
    public int Changed { get; set; }
    public int UncalculatedDays { get; set; }
}
