using System;
using JcStack.Attendance.Calculation;

namespace JcStack.Attendance.Settlement;

/// <summary>本地时间字段（DateTimeKind.Unspecified），供前端直接展示，不再换算时区。</summary>
[Serializable]
public class PeriodDaySegmentDto
{
    public int Index { get; set; }

    /// <summary>班次的名义区间。弹性班在库里没有段，这里是 [最早可到, 最晚该走] 的外包络，
    /// 两个端点属于两种不同的到岗情形，不是一对该打的卡——要展示「这天要求你几点到几点」用 Expected。</summary>
    public DateTime PlannedStartLocal { get; set; }
    public DateTime PlannedEndLocal { get; set; }

    /// <summary>真正据以判罚的区间：弹性到岗钳制到窗口末、并被当天申请收窄之后的结果。
    /// 与 Planned 不同就说明这天被钳制或被申请收窄过，差异本身是要讲给 HR 听的信息。</summary>
    public DateTime ExpectedStartLocal { get; set; }
    public DateTime ExpectedEndLocal { get; set; }

    public DateTime? CheckInLocal { get; set; }
    public DateTime? CheckOutLocal { get; set; }

    /// <summary>折算前的到岗迟了多少、离岗早了多少。判罚阶梯把它折成迟到分钟或旷工分钟，
    /// 折完只剩结果数字，中间这一步不带出来，界面上就会出现「迟到 —、旷工 90 分」这种没人看得懂的组合。</summary>
    public int ArrivalDelayMinutes { get; set; }
    public int DepartureAdvanceMinutes { get; set; }

    /// <summary>该段各自的判罚结果。</summary>
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public int AbsentMinutes { get; set; }

    /// <summary>这段的迟到 / 早退是不是被整段折成了旷工。**不能由前端从「记录为 0 而旷工大于 0」反推**：
    /// 段上的旷工还混着别处来的缺口（如无薪半天），那样反推会在没折算的日子上凭空报出一次折算。
    /// 判据在领域层（<c>SegmentEvaluator.FoldsIntoAbsence</c>），按考勤组当前的阶梯现算，历史日不必重算也能正确显示。</summary>
    public bool LateFoldedIntoAbsence { get; set; }
    public bool EarlyLeaveFoldedIntoAbsence { get; set; }

    public AttendanceIssueFlags Flags { get; set; }
}
