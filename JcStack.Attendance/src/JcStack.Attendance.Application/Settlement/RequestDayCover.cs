using System;
using System.Linq;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

/// <summary>按时刻申请的单在某个排班日里占的时段。重叠归属与折算原因里的时刻共用这一处。</summary>
public static class RequestDayCover
{
    /// <summary>单据时段收到当天打卡窗口内，窗口边界不是单据时刻，只给归属计算用，不可展示。</summary>
    public static UtcInterval Hourly(UtcInterval request, EmployeeDaySchedule schedule)
        => request.Intersect(new UtcInterval(schedule.WindowStartUtc, schedule.WindowEndUtc));

    /// <summary>展示给 HR 的当天起止：只能是单据真实时刻或当天班次的边界。单据跨出当天时（头或尾落在窗口外），
    /// 那一头显示班次上班 / 下班时刻，不显示窗口边界。当天没有班段（无法取班次边界）时返回 null。</summary>
    public static UtcInterval? Shown(UtcInterval request, EmployeeDaySchedule schedule, AttendanceDay day)
    {
        var cover = Hourly(request, schedule);
        if (cover.IsEmpty || day.Segments.Count == 0) return null;
        var start = request.Start > schedule.WindowStartUtc ? cover.Start : day.Segments.Min(x => x.PlannedStartUtc);
        var end = request.End < schedule.WindowEndUtc ? cover.End : day.Segments.Max(x => x.PlannedEndUtc);
        return new UtcInterval(start, end);
    }
}
