using System;
using System.Collections.Generic;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Settlement;

/// <summary>覆盖某天的一张假勤单。复核要看到被驳回 / 审批中 / 已撤销的单，所以状态与审批意见一起给。</summary>
[Serializable]
public class PeriodDayRequestDto
{
    public Guid Id { get; set; }
    public Guid EmployeeId { get; set; }
    public RequestKind Kind { get; set; }
    public LeaveType? LeaveType { get; set; }
    public ImportedRequestStatus Status { get; set; }
    public DateOnly DateFrom { get; set; }
    public DateOnly DateTo { get; set; }
    public string StatedText { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public string? ApprovalComment { get; set; }
    public string ExternalRecordId { get; set; } = string.Empty;
    /// <summary>true 表示这是 HR 补的单，不来自企微。</summary>
    public bool Manual { get; set; }
    /// <summary>HR 补的单是谁、什么时候补的（租户本地时间）；企微来的单为空。姓名查不到时只有 id。</summary>
    public Guid? CreatorId { get; set; }
    public string? CreatorName { get; set; }
    public DateTime? CreatedLocal { get; set; }
    public RequestGranularity? Granularity { get; set; }
    /// <summary>按小时粒度的单才有起止时刻（租户本地时间）；按半天的看 StartPart / EndPart。</summary>
    public DateTime? StartLocal { get; set; }
    public DateTime? EndLocal { get; set; }
    public DayPart? StartPart { get; set; }
    public DayPart? EndPart { get; set; }
    /// <summary>按半天的单换算到班次上的起止（租户本地时间）：起点按起始日的班次、终点按结束日的班次，那天没有班次的一端为空。</summary>
    public DateTime? ResolvedStartLocal { get; set; }
    public DateTime? ResolvedEndLocal { get; set; }
    /// <summary>按半天的单在这一天覆盖的班上时段（租户本地时间）；这天没有班次为空。</summary>
    public DateTime? DayStartLocal { get; set; }
    public DateTime? DayEndLocal { get; set; }
    /// <summary>当天核算实际采用的分钟；未通过或当天没采用为空。</summary>
    public int? EffectiveMinutes { get; set; }
    /// <summary>当天与别的申请重叠的时段。重叠部分只计一张：出差 &gt; 外出 &gt; 请假，同类按先进入核算的那张。</summary>
    public List<PeriodDayRequestOverlapDto> Overlaps { get; set; } = new();
}

/// <summary>周期内的一张补卡申请（任何状态）。</summary>
[Serializable]
public class PeriodMakeupRequestDto
{
    public Guid Id { get; set; }
    public DateOnly Date { get; set; }
    public PunchType? PunchType { get; set; }
    /// <summary>企微「补卡班次」原文。</summary>
    public string? SlotText { get; set; }
    public DateTime PunchTimeLocal { get; set; }
    public ImportedRequestStatus Status { get; set; }
    public string? Reason { get; set; }
    public string? ApprovalComment { get; set; }
    public string ExternalRecordId { get; set; } = string.Empty;
    public bool Manual { get; set; }
    /// <summary>同 <see cref="PeriodDayRequestDto.CreatorId"/>：只有 HR 补的单才有。</summary>
    public Guid? CreatorId { get; set; }
    public string? CreatorName { get; set; }
    public DateTime? CreatedLocal { get; set; }
}

/// <summary>一张申请当天与另一张重叠的一段（租户本地时间）。</summary>
[Serializable]
public class PeriodDayRequestOverlapDto
{
    public Guid OtherRequestId { get; set; }
    public RequestKind OtherKind { get; set; }
    public DateTime StartLocal { get; set; }
    public DateTime EndLocal { get; set; }
    /// <summary>true 表示这段按本单计、另一张不计；false 表示按另一张计。</summary>
    public bool Counted { get; set; }
}

/// <summary>当天窗口内的一张卡。已被纠正作废的卡仍然返回，页面划线显示。</summary>
[Serializable]
public class PeriodDayPunchDto
{
    public Guid Id { get; set; }
    public DateTime AtLocal { get; set; }
    public PunchSource Source { get; set; }
    /// <summary>由企微接口同步写入；否则企微来源的卡来自导入的文件。</summary>
    public bool IsApiSynced { get; set; }
    public PunchKind Kind { get; set; }
    public bool Voided { get; set; }
    /// <summary>企微「打卡状态」里的失效 / 管理员校准标记。</summary>
    public WeComPunchMark WeComMark { get; set; }
    /// <summary>true 表示这张失效卡被同一侧的管理员校准卡取代，核算不计。</summary>
    public bool Superseded { get; set; }
    /// <summary>上班或下班：企微卡取企微「打卡类型」，补卡单生成的卡取补卡类型，其余为空。</summary>
    public PunchType? Side { get; set; }
}
