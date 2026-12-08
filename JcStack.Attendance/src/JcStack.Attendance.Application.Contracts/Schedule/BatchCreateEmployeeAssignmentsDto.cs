using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class BatchCreateEmployeeAssignmentsDto : ExtensibleObject
{
    [MinLength(1), MaxLength(200)]
    public List<Guid> EmployeeIds { get; set; } = new();

    [Required]
    public Guid AttendanceGroupId { get; set; }

    public DateOnly EffectiveDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public bool CloseExistingManual { get; set; } = true;

    /// <summary>覆盖考勤组的排班基准日，套用到批次内每一条分配；留空则跟随考勤组。</summary>
    public DateOnly? AnchorDate { get; set; }
}
