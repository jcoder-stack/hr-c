namespace JcStack.Attendance.Schedule;

/// <summary>HR 核对「没排班有打卡」的结论：这些打卡为什么不需要改排班。</summary>
public enum OffScheduleReason
{
    Overtime = 0,
    Incidental = 1,
    Other = 2
}
