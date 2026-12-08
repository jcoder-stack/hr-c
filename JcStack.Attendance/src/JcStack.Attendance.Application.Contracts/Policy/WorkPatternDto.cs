using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Policy;

[Serializable]
public class WorkPatternDto
{
    public WorkPatternType Type { get; set; }
    public Guid? ShiftId { get; set; }
    public List<DayOfWeek> RestDays { get; set; } = new();
    public List<DayOfWeek> AltRestDays { get; set; } = new();
    public List<Guid?> Sequence { get; set; } = new();
    public DateOnly? AnchorDate { get; set; }

    /// <summary>轮换模式每几周换到下一个班次；其它模式留空。</summary>
    public int? RotationWeeks { get; set; }
}
