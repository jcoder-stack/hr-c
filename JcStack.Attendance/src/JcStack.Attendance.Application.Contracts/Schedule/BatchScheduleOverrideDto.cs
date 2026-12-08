using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class BatchScheduleOverrideDto : ExtensibleObject
{
    [Required]
    public ScheduleOverrideScope Scope { get; set; }

    [Required, MinLength(1), MaxLength(200)]
    public List<Guid> TargetIds { get; set; } = new();

    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public ScheduleOverrideKind Kind { get; set; }
    public Guid? ShiftId { get; set; }

    [StringLength(AttendanceConsts.MaxRemarkLength)]
    public string? Reason { get; set; }
}
