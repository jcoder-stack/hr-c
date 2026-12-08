using System;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class GetScheduleListInput
{
    public Guid EmployeeId { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
}
