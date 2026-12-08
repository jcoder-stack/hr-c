using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Settlement;

/// <summary>待处理的企微无记录人数与天数。</summary>
[Serializable]
public class WeComNoRecordSummaryDto
{
    public int People { get; set; }
    public int Days { get; set; }
}

/// <summary>考勤组、之前的企微规则与起止日期都相同的一组人。</summary>
[Serializable]
public class WeComNoRecordGroupDto
{
    public Guid? AttendanceGroupId { get; set; }
    public string? AttendanceGroupName { get; set; }
    /// <summary>日报缺失之前最后一次观测到的规则；从未有观测为 null。</summary>
    public string? PreviousRuleName { get; set; }
    public long? PreviousRuleId { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    /// <summary>到这个人最近一个可判的日子仍没有日报。</summary>
    public bool Ongoing { get; set; }
    public List<WeComNoRecordPersonDto> People { get; set; } = new();
}

[Serializable]
public class WeComNoRecordPersonDto
{
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    public List<DateOnly> Dates { get; set; } = new();
    /// <summary><see cref="Dates"/> 里的未写入卡。</summary>
    public List<WeComUnwrittenPunchDto> UnwrittenPunches { get; set; } = new();
}

/// <summary>企微有、因没有日报而未写入系统的卡。</summary>
[Serializable]
public class WeComUnwrittenPunchDto
{
    /// <summary>归属日；夜班的卡可能在次日凌晨。</summary>
    public DateOnly Date { get; set; }
    public DateTime TimeLocal { get; set; }
}

/// <summary>这一天所在的一段企微无记录日子。</summary>
[Serializable]
public class PeriodDayWeComNoRecordDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public bool Ongoing { get; set; }
    public string? PreviousRuleName { get; set; }
    public long? PreviousRuleId { get; set; }
}
