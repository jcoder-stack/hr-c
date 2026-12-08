using System;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class CreateEmployeeAssignmentDto : ExtensibleObject
{
    [Required]
    public Guid EmployeeId { get; set; }

    [Required]
    public Guid AttendanceGroupId { get; set; }

    public DateOnly EffectiveDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }

    /// <summary>覆盖考勤组的排班基准日；留空则跟随考勤组。</summary>
    public DateOnly? AnchorDate { get; set; }
}
