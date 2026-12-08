using System;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Calculation;

[Serializable]
public class GetAttendanceDayListInput : ExtensibleObject
{
    [Required]
    public Guid EmployeeId { get; set; }

    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
}
