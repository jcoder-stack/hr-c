using System;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Policy;

[Serializable]
public class CreateUpdateHolidayCalendarDto : ExtensibleObject
{
    [Required, StringLength(AttendanceConsts.MaxCodeLength)]
    public string Code { get; set; } = null!;

    [Range(2000, 2100)]
    public int Year { get; set; }

    [Required, StringLength(AttendanceConsts.MaxNameLength)]
    public string Name { get; set; } = null!;

    public bool IsActive { get; set; } = true;
}
