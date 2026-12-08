using System.Collections.Generic;

namespace JcStack.Attendance.Settlement;

/// <summary>部门考勤表合计区里的可选列：文员那张表的表头里有才出。键是表头去掉空白后的开头几个字。</summary>
public static class DepartmentSheetColumns
{
    public const string Marriage = "婚假";
    public const string OtherLeave = "其他请假";
    public const string LeaveTotal = "请假总时长";
    public const string HourlyWeekdays = "计时周一至周五出勤";
    public const string HourlySixDays = "计时周一至周六出勤";

    public static readonly IReadOnlyList<string> Optional = new[] { Marriage, OtherLeave, LeaveTotal, HourlyWeekdays, HourlySixDays };
}
