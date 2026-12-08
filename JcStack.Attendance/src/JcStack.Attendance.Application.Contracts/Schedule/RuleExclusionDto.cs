using System;
using System.ComponentModel.DataAnnotations;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class RuleExclusionDto
{
    [Required]
    public Guid EmployeeId { get; set; }
}
