using System;

namespace JcStack.Attendance.Import;

/// <summary>批量导入推进作业的技术参数：轮询间隔与最长等待。不是业务口径，测试可改小。</summary>
public class AttendanceBulkImportOptions
{
    public TimeSpan PollDelay { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan MaxWait { get; set; } = TimeSpan.FromMinutes(30);
}
