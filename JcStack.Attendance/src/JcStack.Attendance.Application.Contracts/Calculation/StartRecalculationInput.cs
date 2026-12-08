using System;
using System.Collections.Generic;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Calculation;

[Serializable]
public class StartRecalculationInput : ExtensibleObject
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public List<Guid>? EmployeeIds { get; set; }
}
