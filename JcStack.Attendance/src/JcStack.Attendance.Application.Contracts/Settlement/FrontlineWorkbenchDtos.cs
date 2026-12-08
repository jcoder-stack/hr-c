using System;
using System.Collections.Generic;
using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Settlement;

/// <summary>一线工作台的标题行与综合标签：一线三类每人一行，正班、加班、假勤各「文员 / 系统」与待处理天数。</summary>
[Serializable]
public class FrontlineWorkbenchDto
{
    public string PeriodCode { get; set; } = string.Empty;
    public FrontlineCompareItems CompareItems { get; set; }
    /// <summary>本周期有汇总的一线三类各多少人。</summary>
    public List<FrontlinePayTypeCountDto> Scope { get; set; } = new();
    public FrontlineWorkbenchCountsDto Counts { get; set; } = new();
    public List<FrontlineWorkbenchPersonDto> People { get; set; } = new();
}

[Serializable]
public class FrontlinePayTypeCountDto
{
    public PayType PayType { get; set; }
    public int Count { get; set; }
}

/// <summary>工作台「一线核对」卡的数。</summary>
[Serializable]
public class FrontlineWorkbenchCountsDto
{
    /// <summary>本周期在用的文员表份数。</summary>
    public int ClerkFileCount { get; set; }
    /// <summary>有待处理天（加班待核或文员表不符）的人数。</summary>
    public int PendingPeople { get; set; }
    /// <summary>加班有待核对天的人数。</summary>
    public int OvertimePendingPeople { get; set; }
    /// <summary>文员表有没处理的差异天的人数。</summary>
    public int ClerkDifferPeople { get; set; }
}

[Serializable]
public class FrontlineWorkbenchPersonDto
{
    public Guid EmployeeId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? WeComAccount { get; set; }
    public string? Department { get; set; }
    public PayType? PayType { get; set; }
    /// <summary>文员表来源（文件·表）；不在文员表里为空，文员各列也为空。</summary>
    public string? Source { get; set; }
    /// <summary>人工核算的人不比对。</summary>
    public bool NotCompared { get; set; }
    /// <summary>以下时长都是小时、一位小数；系统加班取周期汇总（即加班核对的生效工时）。</summary>
    public decimal? RegularClerk { get; set; }
    public decimal RegularSystem { get; set; }
    public int RegularPending { get; set; }
    public decimal? OvertimeClerk { get; set; }
    public decimal OvertimeSystem { get; set; }
    /// <summary>本周期加班申请的时长合计；一张申请都没有为空。</summary>
    public decimal? OvertimeRequested { get; set; }
    public int OvertimePending { get; set; }
    public decimal? LeaveClerk { get; set; }
    public decimal LeaveSystem { get; set; }
    public int LeavePending { get; set; }
    /// <summary>待处理的假勤天里，文员记了请假、系统这天一张假单都没有的天数（同催补假单名单口径）。只比小时数时这类天两边都是 0，看不出差异。</summary>
    public int LeaveSlipMissing { get; set; }
    /// <summary>有任一项待处理的天数（同一天多项只算一天）。</summary>
    public int PendingDays { get; set; }
    /// <summary>有差异、已有人定过且没有任何一项待处理的天数；与 <see cref="PendingDays"/> 相加即本人有差异的天数，用作复核进度。</summary>
    public int DecidedDays { get; set; }
}
