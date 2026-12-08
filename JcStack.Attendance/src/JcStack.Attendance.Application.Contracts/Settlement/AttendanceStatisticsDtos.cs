using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class GetAttendanceStatisticsInput
{
    /// <summary>所选的最后一个月（周期编码）。</summary>
    [Required]
    public string Code { get; set; } = default!;
    /// <summary>往前合计几个月，含 <see cref="Code"/> 那个月。</summary>
    [Range(1, AttendanceStatisticsConsts.MaxMonths)]
    public int Months { get; set; } = 1;
    /// <summary>按所选最近一个月汇总行上的部门筛；为空不筛。</summary>
    public string? Department { get; set; }
}

public static class AttendanceStatisticsConsts
{
    public const int MaxMonths = 3;
}

/// <summary>考勤统计：数字取周期汇总行（与月报同一份），出勤率按每人所在那张 HR 版式表的算法。</summary>
public class AttendanceStatisticsDto
{
    /// <summary>从早到晚，共 <see cref="AttendanceStatisticsConsts.MaxMonths"/> 个月；前面几个只用于迟到走势与「较上月」。</summary>
    public List<StatisticsMonthDto> Months { get; set; } = new();
    public List<StatisticsPersonDto> People { get; set; } = new();
    /// <summary>各部门按名称排，最后一行是合计。</summary>
    public List<StatisticsDepartmentDto> Departments { get; set; } = new();
    /// <summary>所选月份里出现过的部门，供筛选。</summary>
    public List<string> DepartmentOptions { get; set; } = new();
}

public class StatisticsMonthDto
{
    /// <summary>这个月没有周期时为空。</summary>
    public string? Code { get; set; }
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    /// <summary>是否在所选月份里（进合计）。</summary>
    public bool Selected { get; set; }
    public bool IsClosed { get; set; }
    /// <summary>为空表示还没汇总过，这个月没有数字。</summary>
    public DateTime? SummarizedAtUtc { get; set; }
    /// <summary>月份没过完时数字截至哪天（昨天）：应出勤与实出勤都只算到这天；过完的月份为空，数字取汇总行。</summary>
    public DateOnly? AsOf { get; set; }
    /// <summary>未封账的所选月份里还没复核的异常人数与天数（全公司）；已封账或不在所选月份里为空。</summary>
    public long? UnreviewedEmployees { get; set; }
    public long? UnreviewedDays { get; set; }
}

public class StatisticsPersonDto
{
    public Guid EmployeeId { get; set; }
    public string? Name { get; set; }
    public string? WeComAccount { get; set; }
    public string? Department { get; set; }
    public PayType? PayType { get; set; }
    public decimal RateNumerator { get; set; }
    public int RateDenominator { get; set; }
    /// <summary>分母为 0（人工核算或没有应出勤）时为空。</summary>
    public decimal? Rate { get; set; }
    public int LateCount { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveCount { get; set; }
    /// <summary>缺上班卡与缺下班卡次数之和。</summary>
    public int MissingCount { get; set; }
    public decimal AbsentDays { get; set; }
    /// <summary>与 <see cref="AttendanceStatisticsDto.Months"/> 一一对应的逐月迟到次数；那个月没有汇总行为空。</summary>
    public List<int?> LateByMonth { get; set; } = new();
}

public class StatisticsDepartmentDto
{
    /// <summary>没有部门的人与合计行都为空，合计行看 <see cref="IsTotal"/>。</summary>
    public string? Department { get; set; }
    public bool IsTotal { get; set; }
    /// <summary>所选月份里有汇总行的人数。</summary>
    public int Headcount { get; set; }
    public decimal RateNumerator { get; set; }
    public int RateDenominator { get; set; }
    public decimal? Rate { get; set; }
    public int LateCount { get; set; }
    /// <summary>只选一个月时为上个月的迟到人次；选多个月或上个月没有数字时为空。</summary>
    public int? PreviousLateCount { get; set; }
    public int LateEmployees { get; set; }
    public int EarlyLeaveCount { get; set; }
    public int MissingCount { get; set; }
    public decimal AbsentDays { get; set; }
}
