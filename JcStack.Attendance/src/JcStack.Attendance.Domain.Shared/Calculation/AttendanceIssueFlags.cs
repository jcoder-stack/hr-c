using System;

namespace JcStack.Attendance.Calculation;

[Flags]
public enum AttendanceIssueFlags
{
    None = 0,
    Late = 1,
    EarlyLeave = 2,
    MissingCheckIn = 4,
    MissingCheckOut = 8,
    Absent = 16,
    /// <summary>排的班与实际打卡对不上：被挑作上班卡的卡自己记的是下班卡，或反过来。当天按排班算的判罚挂起。</summary>
    ShiftMismatch = 32
}
