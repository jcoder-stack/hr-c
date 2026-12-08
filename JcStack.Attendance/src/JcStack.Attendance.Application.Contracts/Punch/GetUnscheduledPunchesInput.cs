using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Punch;

/// <summary>查哪几天有人没排上班却打了卡。日期是租户本地日，可不连续，去重后 1 到 <see cref="AttendanceConsts.MaxUnscheduledPunchDates"/> 个。</summary>
[Serializable]
public class GetUnscheduledPunchesInput
{
    public List<DateOnly> Dates { get; set; } = new();
    /// <summary>含下级部门；员工挂多个部门时任一在范围内即算。</summary>
    public Guid? DepartmentId { get; set; }
}
