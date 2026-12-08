using System;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class EmployeeDayScheduleDto : EntityDto<Guid>
{
    public Guid EmployeeId { get; set; }
    public DateOnly Date { get; set; }
    public DayKind Kind { get; set; }
    public Guid? AttendanceGroupId { get; set; }
    public Guid? ShiftId { get; set; }
    public DateTime WindowStartUtc { get; set; }
    public DateTime WindowEndUtc { get; set; }
    public AssignmentSource AssignmentSource { get; set; }
    public ScheduleDecidedBy DecidedBy { get; set; }
    public int Version { get; set; }
}
