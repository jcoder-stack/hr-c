namespace JcStack.Attendance.Schedule;

/// <summary>「没排班有打卡」某人某天的处理状态；已核对指有一条与当前打卡一致的核对记录。</summary>
public enum OffScheduleStatus
{
    Pending = 0,
    Reviewed = 1
}
