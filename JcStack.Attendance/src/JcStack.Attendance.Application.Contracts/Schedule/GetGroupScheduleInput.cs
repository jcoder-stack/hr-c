using System;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class GetGroupScheduleInput
{
    public Guid AttendanceGroupId { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
}
