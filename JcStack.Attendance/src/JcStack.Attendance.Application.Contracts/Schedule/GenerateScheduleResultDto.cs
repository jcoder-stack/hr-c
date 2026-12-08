using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class GenerateScheduleResultDto
{
    public int EmployeesProcessed { get; set; }
    public int DaysWritten { get; set; }
    public int DaysChanged { get; set; }
    public int DaysRemoved { get; set; }
    public int DaysSkipped { get; set; }
    /// <summary>这次生成覆盖的年份里，默认日历缺失或没有任何条目的那些年。排班照常生成——留空的日历
    /// 会把法定假期排成普通工作日，而排出来的结果看不出区别。</summary>
    public List<int> EmptyDefaultCalendarYears { get; set; } = new();
}
