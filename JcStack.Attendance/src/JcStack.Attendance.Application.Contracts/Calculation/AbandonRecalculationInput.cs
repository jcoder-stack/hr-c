using System;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Calculation;

[Serializable]
public class AbandonRecalculationInput : ExtensibleObject
{
    [Required]
    [StringLength(AttendanceConsts.MaxRemarkLength)]
    public string Reason { get; set; } = null!;
}
