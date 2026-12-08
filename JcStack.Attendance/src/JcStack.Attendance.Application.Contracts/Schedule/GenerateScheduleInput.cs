using System;
using System.Collections.Generic;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class GenerateScheduleInput : ExtensibleObject
{
    public List<Guid> EmployeeIds { get; set; } = new();

    // 为空时取 [今天-1月, 今天+地平线]
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}
