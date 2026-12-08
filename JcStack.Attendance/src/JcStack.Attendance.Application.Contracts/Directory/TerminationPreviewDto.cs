using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Directory;

/// <summary>登记离职日期会改动什么。这是一次抹掉历史排班的操作，提交前必须说得出影响面。</summary>
[Serializable]
public class TerminationPreviewDto
{
    /// <summary>未封账周期内将被移除的排班天数。</summary>
    public int SchedulesRemoved { get; set; }

    /// <summary>其中已判旷工、会随之消失的天数。</summary>
    public int AbsentDaysCleared { get; set; }

    /// <summary>落在已封账周期、一天都不会变的排班天数。</summary>
    public int ClosedDays { get; set; }

    public List<string> ClosedPeriodCodes { get; set; } = new();
}
