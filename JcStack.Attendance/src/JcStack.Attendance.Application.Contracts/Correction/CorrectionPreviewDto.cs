using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Correction;

[Serializable]
public class CorrectionPreviewDayDto
{
    public DateOnly Date { get; set; }
    public DayFiguresDto Before { get; set; } = null!;
    public DayFiguresDto After { get; set; } = null!;
    /// <summary>该天的数字是否真的变了，页面据此只高亮受影响的日子。</summary>
    public bool Changed { get; set; }
}

[Serializable]
public class CorrectionPreviewDto
{
    public List<CorrectionPreviewDayDto> Days { get; set; } = new();

    /// <summary>够一个标准工作日就按天报，否则按小时：HR 读「3 天」比读「24 小时」快。</summary>
    public decimal SuggestedDuration { get; set; }

    public DurationUnit SuggestedUnit { get; set; }

    /// <summary>这条纠正在受影响各天上新增的有效时长合计（分钟）；只有补假勤单有意义，其余形式为 0。</summary>
    public int TotalAppliedMinutes { get; set; }

    /// <summary>撤销「确认无误」时为 true：只是回到未复核，各天数字前后相同。</summary>
    public bool ReviewOnly { get; set; }
}
