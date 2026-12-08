using System;

namespace JcStack.Attendance.Import;

public static class PunchDataEnd
{
    /// <summary>某员工实际可用的打卡数据终点：整体批次与按人批次取较晚者。</summary>
    public static DateOnly? Effective(DateOnly? whole, DateOnly? own)
        => whole is { } w && own is { } o ? (w >= o ? w : o) : whole ?? own;
}
