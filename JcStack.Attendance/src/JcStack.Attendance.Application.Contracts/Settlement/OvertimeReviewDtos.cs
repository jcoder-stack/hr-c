using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using JcStack.Attendance.Directory;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

/// <summary>加班核对的一行：一个人一天，加班申请、系统按打卡算的加班与核对结果摆在一起。</summary>
[Serializable]
public class OvertimeReviewDto
{
    public Guid EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    public PayType? PayType { get; set; }
    public DateOnly Date { get; set; }
    /// <summary>当天有没有加班申请；没有时下面几个申请字段都为空。</summary>
    public bool HasRequest { get; set; }
    /// <summary>申请的开始、结束时刻（相对加班日期 00:00，结束超过 24 小时即到次日）。</summary>
    public TimeSpan? RequestedStartTime { get; set; }
    public TimeSpan? RequestedEndTime { get; set; }
    public int? RequestedMinutes { get; set; }
    public string? Position { get; set; }
    public string? Output { get; set; }
    public string? Remark { get; set; }
    /// <summary>当天归属窗口里最早、最晚的一张打卡（租户时区）；没有打卡为空。</summary>
    public DateTime? FirstPunchLocal { get; set; }
    public DateTime? LastPunchLocal { get; set; }
    /// <summary>系统算加班时套用的班次加班起算时刻（租户本地）；当天没统计加班或还没重算过为空。</summary>
    public TimeSpan? OvertimeStartTime { get; set; }
    /// <summary>当天在岗工时整天记了加班（周六按计薪方式整天转入），起算时刻不起作用。</summary>
    public bool OvertimeWholeDay { get; set; }
    /// <summary>取整前的实际加班分钟（起算时刻之后的在岗时长），供 HR 看系统加班被取整抹掉了多少；当天没统计加班或还没重算过为空。</summary>
    public int? MeasuredMinutes { get; set; }
    /// <summary>非工作日套班次配对后没配成对的卡数；大于 0 时系统加班可能少算，提示 HR 看打卡再定。</summary>
    public int UnpairedPunchCount { get; set; }
    public int SystemMinutes { get; set; }
    /// <summary>计入月报的加班：核对过的按 HR 选的依据，没核对的先记系统按打卡算的数。</summary>
    public int EffectiveMinutes { get; set; }
    public bool Confirmed { get; set; }
    public OvertimeComparison Comparison { get; set; }
    public OvertimeDecisionBasis? Basis { get; set; }
    /// <summary>文员表这天折出的加班分钟；这个人这天不在文员表里、或当天不统计加班时为空。</summary>
    public int? ClerkMinutes { get; set; }
    /// <summary>文员加班与计入的加班对不上、这天还没有 HR 的核对决定。</summary>
    public bool ClerkMismatch { get; set; }
    /// <summary>文员、申请、系统（打卡算出的数）三方怎么对不上。</summary>
    public OvertimeThreeWay ThreeWay { get; set; }
    /// <summary>待核对：没核对的天，或与文员表不符的天。</summary>
    public bool Pending { get; set; }
    public string? DecidedByName { get; set; }
    public DateTime? DecidedAt { get; set; }
}

[Serializable]
public class GetOvertimeReviewsInput : PagedResultRequestDto
{
    /// <summary>true 只看不用再核对的（已核对与一致的），false 只看待核对，空即都看。</summary>
    public bool? Confirmed { get; set; }
    /// <summary>true 只看待核对（没核对或与文员表不符），false 只看不用再核对的。</summary>
    public bool? Pending { get; set; }
    /// <summary>true 只看与文员表不符的天。</summary>
    public bool? ClerkMismatch { get; set; }
    /// <summary>true 只看不用核对的天（申请或文员表与打卡一致、没人定过），false 排除这些天。</summary>
    public bool? Agreed { get; set; }
    /// <summary>只看待核对、三方是这一类的天。</summary>
    public OvertimeThreeWay? ThreeWay { get; set; }
    /// <summary>true 只看有人定过的天。</summary>
    public bool? Decided { get; set; }
    /// <summary>只看一线三类计薪方式（普工计时、计时、计件）。</summary>
    public bool Frontline { get; set; }
    public OvertimeComparison? Comparison { get; set; }
    public Guid? DepartmentId { get; set; }
    public bool IncludeSubDepartments { get; set; } = true;
    public PayType? PayType { get; set; }
    public DateOnly? Date { get; set; }
    /// <summary>姓名或账号关键字。</summary>
    public string? Filter { get; set; }
    /// <summary>按人分组：按人分页（一个人的天不拆到两页），TotalCount 是人数，并返回每人的合计；默认按天分页、不一致的排最前。</summary>
    public bool ByEmployee { get; set; }
    /// <summary>只看这一个人。</summary>
    public Guid? EmployeeId { get; set; }
}

/// <summary>按人分组时一个人在当前筛选下的合计。</summary>
[Serializable]
public class OvertimeReviewGroupDto
{
    public Guid EmployeeId { get; set; }
    public int DayCount { get; set; }
    /// <summary>有申请的天的申请时长合计。</summary>
    public int RequestedMinutes { get; set; }
    /// <summary>文员表这些天的加班合计；这个人这些天都不在文员表里为空。</summary>
    public int? ClerkMinutes { get; set; }
    public int MeasuredMinutes { get; set; }
    public int SystemMinutes { get; set; }
    public int EffectiveMinutes { get; set; }
    public int PendingCount { get; set; }
    /// <summary>待核对的天里两方一致、只有一方不同的天数（可照多数定的天）。</summary>
    public int OddOneOutCount { get; set; }
}

/// <summary>导出加班核对列表；筛选字段与列表相同，不分页。</summary>
[Serializable]
public class ExportOvertimeReviewsInput
{
    public bool? Confirmed { get; set; }
    /// <summary>true 只看待核对（没核对或与文员表不符），false 只看不用再核对的。</summary>
    public bool? Pending { get; set; }
    /// <summary>true 只看与文员表不符的天。</summary>
    public bool? ClerkMismatch { get; set; }
    /// <summary>true 只看不用核对的天（申请或文员表与打卡一致、没人定过），false 排除这些天。</summary>
    public bool? Agreed { get; set; }
    /// <summary>只看待核对、三方是这一类的天。</summary>
    public OvertimeThreeWay? ThreeWay { get; set; }
    /// <summary>true 只看有人定过的天。</summary>
    public bool? Decided { get; set; }
    /// <summary>只看一线三类计薪方式（普工计时、计时、计件）。</summary>
    public bool Frontline { get; set; }
    public OvertimeComparison? Comparison { get; set; }
    public Guid? DepartmentId { get; set; }
    public bool IncludeSubDepartments { get; set; } = true;
    public PayType? PayType { get; set; }
    public DateOnly? Date { get; set; }
    public string? Filter { get; set; }
    public bool ByEmployee { get; set; }
    public Guid? EmployeeId { get; set; }
}

[Serializable]
public class OvertimeReviewListResultDto : PagedResultDto<OvertimeReviewDto>
{
    /// <summary>以下计数只受部门、计薪方式、日期、关键字筛选影响，不受状态与对比结果筛选影响。</summary>
    public int PendingDiffersCount { get; set; }
    public int PendingUnrequestedCount { get; set; }
    /// <summary>HR 核对过的天。</summary>
    public int ConfirmedCount { get; set; }
    /// <summary>申请与系统一致、不用核对的天（HR 没另行核对过）。</summary>
    public int AgreedCount { get; set; }
    /// <summary>还有待核对天的人数。</summary>
    public int PendingEmployeeCount { get; set; }
    /// <summary>待核对的天（含与文员表不符）。</summary>
    public int PendingCount { get; set; }
    /// <summary>与文员表不符的天。</summary>
    public int ClerkMismatchCount { get; set; }
    /// <summary>待核对的天按三方分类各多少天；不受状态与对比结果筛选影响。</summary>
    public List<OvertimeThreeWayCountDto> ThreeWayCounts { get; set; } = new();
    /// <summary>按人分组时本页每个人的合计，顺序与 Items 里人的顺序一致；不分组时为空。</summary>
    public List<OvertimeReviewGroupDto>? Groups { get; set; }
}

[Serializable]
public class OvertimeThreeWayCountDto
{
    public OvertimeThreeWay ThreeWay { get; set; }
    public int Count { get; set; }
}

[Serializable]
public class OvertimeReviewDayKeyDto
{
    public Guid EmployeeId { get; set; }
    public DateOnly Date { get; set; }
}

[Serializable]
public class ResolveOvertimeReviewsInput
{
    [Required, MinLength(1), MaxLength(AttendanceConsts.MaxOvertimeReviewBatch)]
    public List<OvertimeReviewDayKeyDto> Days { get; set; } = new();
    public OvertimeDecisionBasis Basis { get; set; }
    /// <summary>依据为手动时必填；以文员为准时由系统取文员表折出的数，不看这里。</summary>
    [Range(0, 24 * 60)]
    public int? ManualMinutes { get; set; }
}

/// <summary>对筛选条件下全部待核对的行一次核对；筛选字段与列表相同，状态固定为待核对。</summary>
[Serializable]
public class ResolveFilteredOvertimeReviewsInput
{
    /// <summary>true 只处理与文员表不符的天。</summary>
    public bool? ClerkMismatch { get; set; }
    /// <summary>只处理三方是这一类的天（如「申请不同」的天照文员与系统定）。</summary>
    public OvertimeThreeWay? ThreeWay { get; set; }
    /// <summary>只处理一线三类计薪方式。</summary>
    public bool Frontline { get; set; }
    public OvertimeComparison? Comparison { get; set; }
    public Guid? DepartmentId { get; set; }
    public bool IncludeSubDepartments { get; set; } = true;
    public PayType? PayType { get; set; }
    public DateOnly? Date { get; set; }
    public string? Filter { get; set; }
    /// <summary>只处理这一个人（按人分组时在一个人的合计行上一次处理）。</summary>
    public Guid? EmployeeId { get; set; }
    /// <summary>以系统、以申请或以文员为准；手填不能批量。</summary>
    public OvertimeDecisionBasis Basis { get; set; }
}

[Serializable]
public class OvertimeReviewBatchResultDto
{
    public int ResolvedCount { get; set; }
    /// <summary>选了以申请（文员）为准、但当天没有申请（文员表里没有这天）而跳过的行数。</summary>
    public int SkippedCount { get; set; }
}

[Serializable]
public class RevokeOvertimeReviewsInput
{
    [Required, MinLength(1), MaxLength(AttendanceConsts.MaxOvertimeReviewBatch)]
    public List<OvertimeReviewDayKeyDto> Days { get; set; } = new();
}
