using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Schedule;

[Serializable]
public class RosterEmployeeDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public string? EmployeeNo { get; set; }
    public string? DepartmentName { get; set; }
    /// <summary>视图里不在职的日子（入职前、离职后、两段任职之间），这些天本就没有排班，不是「还没生成」。</summary>
    public List<DateOnly> InactiveDates { get; set; } = new();
}

[Serializable]
public class RosterDto
{
    public List<RosterEmployeeDto> Employees { get; set; } = new();
    public List<EmployeeDayScheduleDto> Days { get; set; } = new();
    public List<ScheduleOverrideDto> Overrides { get; set; } = new();
}
