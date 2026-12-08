using System;
using System.Collections.Generic;
using JcStack.Attendance.Policy;

namespace JcStack.Attendance.Settlement;

/// <summary>当天加班怎么来的：计入加班的时段（租户本地时刻）、取整前分钟与核算时套用的取整规则。</summary>
[Serializable]
public class PeriodDayOvertimeDto
{
    public List<PeriodDayOvertimeSpanDto> Spans { get; set; } = new();
    public int MeasuredMinutes { get; set; }
    /// <summary>取整步长，0 = 按实际分钟。</summary>
    public int RoundingMinutes { get; set; }
    public RoundingMode? RoundingMode { get; set; }
    /// <summary>每日封顶，空 = 不封顶。</summary>
    public int? DailyCapMinutes { get; set; }
    /// <summary>加班起步分钟，不足记 0；空 = 不设起步。</summary>
    public int? MinimumMinutes { get; set; }
    /// <summary>取整容忍分钟：向下取整时离下一档差这么多分钟以内算满；空 = 不容忍。</summary>
    public int? RoundingToleranceMinutes { get; set; }
    /// <summary>这个工作日的在岗工时整天记了加班（按计薪方式配的周六出勤工时记加班），正班工时为 0。</summary>
    public bool WholeDay { get; set; }
    /// <summary>非工作日套班次配对后没配成对的卡数；大于 0 时加班可能少算。</summary>
    public int UnpairedPunchCount { get; set; }
}

/// <summary>当天的加班核对：加班申请、系统加班与计入月报的加班。当天有申请、有系统加班或有核对决定时才有。</summary>
[Serializable]
public class PeriodDayOvertimeReviewDto
{
    /// <summary>加班申请的时长；当天没有申请为空。</summary>
    public int? RequestedMinutes { get; set; }
    public int SystemMinutes { get; set; }
    public int EffectiveMinutes { get; set; }
    public bool Confirmed { get; set; }
    public OvertimeComparison Comparison { get; set; }
    public OvertimeDecisionBasis? Basis { get; set; }
}

[Serializable]
public class PeriodDayOvertimeSpanDto
{
    public DateTime StartLocal { get; set; }
    public DateTime EndLocal { get; set; }
}
