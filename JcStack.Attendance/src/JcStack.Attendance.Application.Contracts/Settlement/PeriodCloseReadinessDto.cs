using System;
using System.Collections.Generic;

namespace JcStack.Attendance.Settlement;

/// <summary>封账前检查：阻断项与封账共用同一判定，提醒项不阻断，口径沿用工作台。</summary>
public class PeriodCloseReadinessDto
{
    public string Code { get; set; } = default!;
    public bool CanClose { get; set; }
    public List<PeriodCloseBlockerDto> Blockers { get; set; } = new();
    public int UncalculatedDays { get; set; }
    public int UnreviewedEmployees { get; set; }
    /// <summary>班次与打卡不符且未确认的人数与天数；只提醒，不阻断封账。</summary>
    public int ShiftMismatchPendingEmployees { get; set; }
    public int ShiftMismatchPendingDays { get; set; }
    /// <summary>企微无记录且未处理的人数与天数；只提醒，不阻断封账。</summary>
    public int WeComNoRecordEmployees { get; set; }
    public int WeComNoRecordDays { get; set; }
    public int SetupIssueCount { get; set; }
    public bool ConfigChangedSinceLastRun { get; set; }
    public bool ImportedSinceLastRun { get; set; }
}

public class PeriodCloseBlockerDto
{
    public PeriodCloseBlocker Kind { get; set; }
    public Guid? RunId { get; set; }
}
