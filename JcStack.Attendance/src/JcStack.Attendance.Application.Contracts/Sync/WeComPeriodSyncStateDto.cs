using System;

namespace JcStack.Attendance.Sync;

[Serializable]
public class WeComPeriodSyncStateDto
{
    /// <summary>None 表示可以同步；否则是被挡住的原因。</summary>
    public PeriodSyncBlock Block { get; set; }

    /// <summary>可同步时的起点与终点（当地日期）：周期范围，起点不早于开始同步日期，终点不晚于今天。</summary>
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }

    /// <summary>可同步时的假勤范围（当地日期）：日子与这段有交集的审批单才写入，由【设置】的假勤同步范围决定。</summary>
    public DateOnly? ApprovalFrom { get; set; }
    public DateOnly? ApprovalTo { get; set; }

    /// <summary>有企微考勤同步排队或运行中。同一时间只允许一次，所以不区分周期。</summary>
    public bool Active { get; set; }

    /// <summary>这个周期最近一次整期同步；没有同步过为 null。</summary>
    public WeComPeriodSyncRunDto? LastRun { get; set; }
}
