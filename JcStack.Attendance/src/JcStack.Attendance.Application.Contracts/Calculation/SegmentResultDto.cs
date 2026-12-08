using System;

namespace JcStack.Attendance.Calculation;

[Serializable]
public class SegmentResultDto
{
    public int Index { get; set; }
    public DateTime PlannedStartUtc { get; set; }
    public DateTime PlannedEndUtc { get; set; }
    public DateTime ExpectedStartUtc { get; set; }
    public DateTime ExpectedEndUtc { get; set; }
    public DateTime? CheckInUtc { get; set; }
    public DateTime? CheckOutUtc { get; set; }
    public int WorkMinutes { get; set; }
    public int ArrivalDelayMinutes { get; set; }
    public int DepartureAdvanceMinutes { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public int AbsentMinutes { get; set; }
    public AttendanceIssueFlags Flags { get; set; }
}
