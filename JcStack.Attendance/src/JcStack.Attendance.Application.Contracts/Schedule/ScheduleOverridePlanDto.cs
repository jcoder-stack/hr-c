using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Schedule;

/// <summary>一批排班覆盖写入前的影响面：逐人逐日的现状与写入后的排班，以及合计。</summary>
[Serializable]
public class ScheduleOverridePlanDto
{
    public List<ScheduleOverridePlanDayDto> Days { get; set; } = new();
    public int ChangedDays { get; set; }
    /// <summary>既未改变、也不在封账期内、也不是解析不出的天数；与 <see cref="ChangedDays"/>、<see cref="ClosedDays"/>、<see cref="UnresolvedDays"/> 相加即 <see cref="Days"/> 条数。</summary>
    public int UnchangedDays { get; set; }
    public int ClosedDays { get; set; }
    public int UnresolvedDays { get; set; }
    /// <summary>会改变且已有日结果的天数，即写入后需要重算的天数。</summary>
    public int CalculatedDays { get; set; }
    public int Employees { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
}

/// <summary>某人某天的排班现状（From）与覆盖写入后的排班（To）；没有排班行或不在职时对应一侧为空。</summary>
[Serializable]
public class ScheduleOverridePlanDayDto
{
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = null!;
    public string? WeComAccount { get; set; }
    public DateOnly Date { get; set; }
    public DayKind? FromKind { get; set; }
    public string? FromShiftName { get; set; }
    public DayKind? ToKind { get; set; }
    public string? ToShiftName { get; set; }
    public bool Changed { get; set; }
    /// <summary>这天已有日结果，排班改了要重算才会生效。</summary>
    public bool Calculated { get; set; }
    /// <summary>这天在已封账周期内，写入后重排不会改它。</summary>
    public bool Closed { get; set; }
    /// <summary>这天解析不出排班（如改成上班却没给班次、那天模式又是休息），写入后重排会跳过它、保留现状。</summary>
    public bool Unresolved { get; set; }
}
