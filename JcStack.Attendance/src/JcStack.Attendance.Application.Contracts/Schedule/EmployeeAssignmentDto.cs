using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class EmployeeAssignmentDto : ExtensibleFullAuditedEntityDto<Guid>
{
    public Guid EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? WeComAccount { get; set; }
    public Guid AttendanceGroupId { get; set; }
    public DateOnly EffectiveDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public AssignmentSource Source { get; set; }
    public Guid? RuleId { get; set; }
    public DateOnly? AnchorDate { get; set; }
}
