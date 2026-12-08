using System;
using System.Collections.Generic;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class RecalculatePeriodInput : ExtensibleObject
{
    public List<Guid>? EmployeeIds { get; set; }
}
