using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.OvertimeMachine;

[Serializable]
public class GetOvertimeMachineListInput : PagedAndSortedResultRequestDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    /// <summary>含下级部门。</summary>
    public Guid? DepartmentId { get; set; }
    /// <summary>按列表显示的考勤组（区间内最后一个有排班日的组）筛。</summary>
    public Guid? AttendanceGroupId { get; set; }
    public bool? HasIssue { get; set; }
    /// <summary>有效时长1 的合计小于这么多小时，正好等于不算；空为不筛。</summary>
    public decimal? Valid1HoursBelow { get; set; }
    /// <summary>有效时长2 的合计小于这么多小时，正好等于不算；空为不筛。</summary>
    public decimal? Valid2HoursBelow { get; set; }
    /// <summary>有效时长1 是否达到目标；没有目标的人两种都不在内，空为不筛。</summary>
    public bool? Valid1Reached { get; set; }
    /// <summary>有效时长2 是否达到目标；没有目标的人两种都不在内，空为不筛。</summary>
    public bool? Valid2Reached { get; set; }
    /// <summary>按达标趋势筛；没有趋势的人两种都不在内，空为不筛。</summary>
    public bool? TrendReached { get; set; }
    /// <summary>姓名或企微账号。</summary>
    public string? Filter { get; set; }
}

[Serializable]
public class GetOvertimeMachineIssuesInput : PagedAndSortedResultRequestDto
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    /// <summary>含下级部门。</summary>
    public Guid? DepartmentId { get; set; }
    /// <summary>按当天所在的考勤组筛。</summary>
    public Guid? AttendanceGroupId { get; set; }
    /// <summary>空为全部异常（不含没有规则）；指定没有规则只看那些天；None 不是异常，结果为空。</summary>
    public OvertimeMachineIssue? Issue { get; set; }
    /// <summary>姓名或企微账号。</summary>
    public string? Filter { get; set; }
}

public class OvertimeMachineListDto : PagedResultDto<OvertimeMachineRowDto>
{
    /// <summary>当前筛选的全体，不只这一页。</summary>
    public OvertimeMachineTotalsDto Totals { get; set; } = new();
}

public class OvertimeMachineTotalsDto
{
    public int People { get; set; }
    public int WorkdayMinutes { get; set; }
    public int RestDayMinutes { get; set; }
    /// <summary>有效时长2：实际分钟。</summary>
    public int TotalMinutes { get; set; }
    /// <summary>有效时长1：末卡没过门槛的工作日记 0；没配门槛等于 <see cref="TotalMinutes"/>。</summary>
    public int ThresholdTotalMinutes { get; set; }
    /// <summary>有效时长1 没达到目标的人数；没有可比的目标（没设，或区间跨月）为空，无从折算目标的人不数。</summary>
    public int? Valid1MissedPeople { get; set; }
    /// <summary>有效时长2 没达到目标的人数，空的含义同上。</summary>
    public int? Valid2MissedPeople { get; set; }
    /// <summary>达标趋势为「预计达不到」的人数；这次查询不在推算范围（没有目标、不是当月、不从 1 日起或止日早于昨天），或有人没达标却谁都推算不出来（截止日前还没有工作日），为空。</summary>
    public int? TrendMissedPeople { get; set; }
    /// <summary>推算用到的数据截止日：昨天与最近一次导入的最后一张卡中较早的那天；不推算时为空。</summary>
    public DateOnly? ProjectionAsOf { get; set; }
    /// <summary>异常天数合计，口径同行内 <see cref="OvertimeMachineRowDto.IssueDays"/>。</summary>
    public int IssueDays { get; set; }
}

public class OvertimeMachineRowDto
{
    public Guid EmployeeId { get; set; }
    public string Name { get; set; } = null!;
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
    public string? AttendanceGroupName { get; set; }
    /// <summary>加班分钟大于 0 的天数。</summary>
    public int OvertimeDays { get; set; }
    public int WorkdayMinutes { get; set; }
    public int RestDayMinutes { get; set; }
    /// <summary>有效时长2：实际分钟。</summary>
    public int TotalMinutes { get; set; }
    /// <summary>有效时长1：末卡没过门槛的工作日记 0；没配门槛等于 <see cref="TotalMinutes"/>。</summary>
    public int ThresholdTotalMinutes { get; set; }
    /// <summary>本人当月的目标时长，入离职按工作日折算；只有列表给出，没设目标、区间跨月或无从折算为空。</summary>
    public decimal? TargetHours { get; set; }
    /// <summary>有效时长1 是否达到目标；没有目标为空。</summary>
    public bool? Valid1Reached { get; set; }
    /// <summary>有效时长2 是否达到目标；没有目标为空。</summary>
    public bool? Valid2Reached { get; set; }
    /// <summary>推测的月底有效时长2（分钟）：已有时长按已过工作日（到昨天）摊到本人当月全部工作日。只在查询从当月 1 日起、止日不早于昨天、尚未达标时给出。</summary>
    public int? ProjectedMinutes { get; set; }
    /// <summary>推测月底能否达到目标；条件同 <see cref="ProjectedMinutes"/>，无从推算为空。</summary>
    public bool? TrendReached { get; set; }
    /// <summary>不含「考勤组没有规则」的天，那些在 <see cref="NoRuleDays"/>。</summary>
    public int IssueDays { get; set; }
    public int NoRuleDays { get; set; }
}

public class OvertimeMachineEmployeeDto : OvertimeMachineRowDto
{
    /// <summary>区间内任一天所在的考勤组有规则。</summary>
    public bool HasRule { get; set; }
    /// <summary>只有有卡的天，按日期。</summary>
    public List<OvertimeMachineDayDto> Days { get; set; } = new();
}

public class OvertimeMachineDayDto
{
    public DateOnly Date { get; set; }
    public bool IsWorkday { get; set; }
    /// <summary>本地时间 yyyy-MM-ddTHH:mm；次日凌晨归到当天的卡带次日日期。</summary>
    public List<string> Punches { get; set; } = new();
    /// <summary>工作日适用的规则起算时刻，本地时间 yyyy-MM-ddTHH:mm；没有计入加班的天也给，非工作日或没有规则的天为空。</summary>
    public string? RuleStartTime { get; set; }
    /// <summary>计时起点，本地时间 yyyy-MM-ddTHH:mm；不计时的天为空。</summary>
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
    /// <summary>有效时长2：实际分钟，已扣掉 <see cref="LunchMinutes"/>。</summary>
    public int Minutes { get; set; }
    /// <summary>有效时长1：末卡没过门槛的工作日记 0；没配门槛等于 <see cref="Minutes"/>。</summary>
    public int ThresholdMinutes { get; set; }
    /// <summary>非工作日扣掉的午休分钟。</summary>
    public int LunchMinutes { get; set; }
    public OvertimeMachineIssue Issue { get; set; }
    public string? AttendanceGroupName { get; set; }
}

/// <summary>一人一天一行的异常。</summary>
public class OvertimeMachineIssueDayDto : OvertimeMachineDayDto
{
    public Guid EmployeeId { get; set; }
    public string Name { get; set; } = null!;
    public string? WeComAccount { get; set; }
    public string? DepartmentName { get; set; }
}

public class OvertimeMachineIssueListDto : PagedResultDto<OvertimeMachineIssueDayDto>
{
    /// <summary>当前部门、考勤组、姓名筛选下各原因的天数，不随原因筛选变；含「考勤组没有规则」，没有的原因不列。</summary>
    public List<OvertimeMachineIssueCountDto> Counts { get; set; } = new();
}

public class OvertimeMachineIssueCountDto
{
    public OvertimeMachineIssue Issue { get; set; }
    public int Days { get; set; }
}

public class OvertimeMachinePersonDto : EntityDto<Guid>
{
    public string MachineNo { get; set; } = null!;
    public string MachineName { get; set; } = null!;
    public Guid? EmployeeId { get; set; }
    public string? EmployeeName { get; set; }
    public string? WeComAccount { get; set; }
    public int CardCount { get; set; }
    public DateOnly? FirstDate { get; set; }
    public DateOnly? LastDate { get; set; }
}

public class AssignOvertimeMachinePersonDto
{
    public Guid? EmployeeId { get; set; }
}

public class OvertimeMachineRuleDto : EntityDto<Guid>
{
    public Guid AttendanceGroupId { get; set; }
    public string? AttendanceGroupName { get; set; }
    public DateOnly EffectiveFrom { get; set; }
    public TimeSpan? StartTime { get; set; }
    public TimeSpan? NightCutoff { get; set; }
    /// <summary>工作日末卡早于它，有效时长1 记 0；空为不设门槛。</summary>
    public TimeSpan? MinLastPunch { get; set; }
    /// <summary>非工作日的起止完整盖住午休时扣掉整段；与 <see cref="LunchEnd"/> 同填或同空，都空不扣。</summary>
    public TimeSpan? LunchStart { get; set; }
    public TimeSpan? LunchEnd { get; set; }
    /// <summary>自生效日起不统计。</summary>
    public bool Stopped { get; set; }
}

/// <summary>要么给起算与截止两个时刻（可另给门槛与午休），要么 <see cref="Stopped"/>，不能都给或都不给。</summary>
public class SaveOvertimeMachineRuleDto
{
    public Guid AttendanceGroupId { get; set; }
    /// <summary>可空只为认出漏传，漏传即拒绝。</summary>
    [Required]
    public DateOnly? EffectiveFrom { get; set; }
    public TimeSpan? StartTime { get; set; }
    public TimeSpan? NightCutoff { get; set; }
    /// <summary>工作日末卡早于它，有效时长1 记 0；空为不设门槛。</summary>
    public TimeSpan? MinLastPunch { get; set; }
    /// <summary>非工作日的起止完整盖住午休时扣掉整段；与 <see cref="LunchEnd"/> 同填或同空，都空不扣。</summary>
    public TimeSpan? LunchStart { get; set; }
    public TimeSpan? LunchEnd { get; set; }
    public bool Stopped { get; set; }
}

public class OvertimeMachineTargetDto
{
    /// <summary>每月目标时长（小时），空为没有目标。</summary>
    public decimal? Hours { get; set; }
}

public class OvertimeMachineOptionDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
}

public class OvertimeMachineOptionsDto
{
    public List<OvertimeMachineOptionDto> Departments { get; set; } = new();
    public List<OvertimeMachineOptionDto> AttendanceGroups { get; set; } = new();
}
