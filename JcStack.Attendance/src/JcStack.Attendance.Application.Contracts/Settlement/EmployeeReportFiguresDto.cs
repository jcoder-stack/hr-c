using JcStack.Attendance.Directory;

namespace JcStack.Attendance.Settlement;

/// <summary>个人页数字卡上的出勤数：与这个人所在的那张 HR 版式表（月薪或一线三张之一）同一算法，含迟到早退累计折事假，导出表里的同名列逐格一致。</summary>
public class EmployeeReportFiguresDto
{
    /// <summary>落在哪张表：月薪（含未标计薪方式）或普工计时、计时、计件。</summary>
    public PayType Sheet { get; set; }
    /// <summary>月薪表的应出勤天数；一线表的应出勤天数(周一至周六)。</summary>
    public int ScheduledDays { get; set; }
    /// <summary>月薪表的实际出勤天数；一线表的实际出勤天数(周一至周六)。</summary>
    public decimal ActualDays { get; set; }
    /// <summary>月薪表的总出勤天数；一线表没有这一列，为空。</summary>
    public decimal? TotalDays { get; set; }
    /// <summary>月薪表的月缺勤天数；一线表的月缺勤总天数(周一至周六)。</summary>
    public decimal AbsenceDays { get; set; }
    public int? WeekdayScheduledDays { get; set; }
    public decimal? WeekdayActualDays { get; set; }
    public decimal? WeekdayAbsenceDays { get; set; }
    /// <summary>一线表的出勤率（小数，如 0.906）；应出勤为 0 或月薪表时为空。</summary>
    public decimal? AttendanceRate { get; set; }
    /// <summary>出勤率的分子：一线表照各表公式（出勤率 = 分子 ÷ 应出勤天数(周一至周六)），月薪表为总出勤天数（个人页按 总出勤 ÷ 应出勤）。</summary>
    public decimal AttendanceRateNumerator { get; set; }
    /// <summary>计时表的正常出勤工时(H)；其他表为空。</summary>
    public decimal? NormalHours { get; set; }
    /// <summary>迟到早退累计折掉的事假天数，已从实际出勤里减去；没有这条规则或没超门槛为 0。</summary>
    public decimal PenaltyDays { get; set; }
}
