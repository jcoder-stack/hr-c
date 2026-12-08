namespace JcStack.Attendance.Correction;

/// <summary>假勤对比里 HR 选定的一边：系统按班内时段与申请口径算的时长，或企微统计时长。</summary>
public enum LeaveDurationSide
{
    System = 0,
    Stated = 1
}
