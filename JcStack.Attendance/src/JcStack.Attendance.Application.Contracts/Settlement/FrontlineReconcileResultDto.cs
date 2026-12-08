using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class FrontlineReconcileResultDto
{
    public string PeriodCode { get; set; } = null!;
    /// <summary>这次比了哪些项：没勾的项不作为逐日原因，月合计照显示但不算对不上；人数与待处理天数都按勾上的项计。</summary>
    public FrontlineCompareItems CompareItems { get; set; }
    /// <summary>这个周期对账在用的文员表，每个文件名一份；为空表示还没导入过。</summary>
    public List<FrontlineFileDto> Files { get; set; } = new();
    public DateTime? SummarizedAtUtc { get; set; }
    public bool SummaryOutdated { get; set; }
    public List<FrontlineSheetDto> Sheets { get; set; } = new();
    public int AgreePeople { get; set; }
    public int DifferPeople { get; set; }
    /// <summary>人工核算的人：不比，以 HR 人工核算表为准。</summary>
    public int NotComparedPeople { get; set; }
    /// <summary>对上姓名的人，有待处理差异的排前面。</summary>
    public List<FrontlinePersonDto> People { get; set; } = new();
    public List<FrontlineUnmatchedDto> OnlyInSheet { get; set; } = new();
}

[Serializable]
public class FrontlineFileDto
{
    public string FileName { get; set; } = null!;
    /// <summary>导入批次；为空的是改用数据源导入之前在对账页整体上传的内容，不能回滚，导入同名文件即替换。</summary>
    public Guid? ImportBatchId { get; set; }
    public DateTime SavedAtUtc { get; set; }
    public string? SavedByName { get; set; }
}

/// <summary>工作台卡片用的概况，与对账页同一次比对。</summary>
[Serializable]
public class FrontlineReconcileCountsDto
{
    /// <summary>这个周期导入过文员表。</summary>
    public bool Imported { get; set; }
    public int DifferPeople { get; set; }
    public int PendingDays { get; set; }
}

[Serializable]
public class FrontlineSheetDto
{
    public string FileName { get; set; } = null!;
    public string SheetName { get; set; } = null!;
    public string Title { get; set; } = "";
    /// <summary>认出的月份，yyyy-MM；认不出为空。</summary>
    public string? Month { get; set; }
    public bool Used { get; set; }
    /// <summary>没用这张表的原因。</summary>
    public string? SkipReason { get; set; }
    /// <summary>用了这张表、但要提醒的事，如星期行与月份对不上。</summary>
    public string? Note { get; set; }
    public int People { get; set; }
}

[Serializable]
public class FrontlineUnmatchedDto
{
    public string Name { get; set; } = null!;
    public string Source { get; set; } = null!;
    /// <summary>NotFound：本周期汇总里没有这个姓名；Duplicate：同名不止一人。</summary>
    public string Reason { get; set; } = null!;
}

[Serializable]
public class FrontlinePersonDto
{
    public Guid EmployeeId { get; set; }
    public string Name { get; set; } = null!;
    public string? WeComAccount { get; set; }
    public string? Department { get; set; }
    /// <summary>汇总时的考勤组名快照。</summary>
    public string? AttendanceGroup { get; set; }
    public string Source { get; set; } = null!;
    public SettlementMode SettlementMode { get; set; }
    /// <summary>对不上、还没选的天数。</summary>
    public int PendingDays { get; set; }
    public List<FrontlineTotalDto> Totals { get; set; } = new();
    /// <summary>文员表上这个人的每一天（逐人逐天视图要整月）；对不上的 Issues 非 None。</summary>
    public List<FrontlineDayDto> Days { get; set; } = new();
}

[Serializable]
public class FrontlineLeaveDto
{
    public LeaveType LeaveType { get; set; }
    public int Minutes { get; set; }
}

[Serializable]
public class FrontlineTotalDto
{
    public string Key { get; set; } = null!;
    public string Unit { get; set; } = null!;
    public string TheirText { get; set; } = "";
    public decimal? Theirs { get; set; }
    public decimal Ours { get; set; }
    public bool Agree { get; set; }
    /// <summary>忽略加班时的加班总时长、忽略假别时的各假别：两边的数照显示，Agree 恒为真。</summary>
    public bool Ignored { get; set; }
}

[Serializable]
public class FrontlineDayDto
{
    public DateOnly Date { get; set; }
    public string TheirText { get; set; } = "";
    public decimal? TheirHours { get; set; }
    public ClerkMarks TheirMarks { get; set; }
    /// <summary>文员这天折出的请假小时（正班时长减文员在岗小时，一位小数）；没写请假符号时为空。</summary>
    public decimal? TheirLeaveHours { get; set; }
    /// <summary>文员加班行这天的小时数，没写为 0。</summary>
    public decimal TheirOvertimeHours { get; set; }
    public DayKind? OurDayKind { get; set; }
    public decimal OurHours { get; set; }
    /// <summary>系统当天的加班小时（一位小数）；当天所在组没开统计加班时为 0。</summary>
    public decimal OurOvertimeHours { get; set; }
    /// <summary>当天所在考勤组开了统计加班：加班行参与比对，以文员为准时一并记加班。</summary>
    public bool OurOvertimeCounted { get; set; }
    /// <summary>文员这天折出的加班（小时），与逐日比对同一个口径；当天不统计加班时为空。以文员为准核对加班时取这个数。</summary>
    public decimal? TheirEffectiveOvertime { get; set; }
    /// <summary>这天的加班核对决定；有决定的天不再算加班差异。</summary>
    public OvertimeDecisionBasis? OvertimeBasis { get; set; }
    /// <summary>系统当天记的请假，按假别合计分钟。</summary>
    public List<FrontlineLeaveDto> OurLeaves { get; set; } = new();
    public int OurAbsentMinutes { get; set; }
    /// <summary>系统当天的判定标志（缺上班卡、缺下班卡、迟到、早退等），文员表只记结果，HR 要看系统为什么少算。</summary>
    public AttendanceIssueFlags OurIssueFlags { get; set; }
    public int OurLateMinutes { get; set; }
    public int OurEarlyLeaveMinutes { get; set; }
    public int OurPunchCount { get; set; }
    /// <summary>系统当天排的班次名；没排班或休息日为空。只在这天有差异时给。</summary>
    public string? OurShiftName { get; set; }
    /// <summary>当天归属窗口内（没排班按当地自然日）的首、末张卡，当地时间；只在这天有差异时给。</summary>
    public DateTime? OurFirstPunchLocal { get; set; }
    public DateTime? OurLastPunchLocal { get; set; }
    public bool OurPending { get; set; }
    public FrontlineDayIssue Issues { get; set; }
    public FrontlineDecision Decision { get; set; }
    /// <summary>选择时文员那一格与现在的不同：以系统为准的回到待处理；以文员为准的仍按选择时的值生效，要改请解除后重选。</summary>
    public bool DecisionStale { get; set; }
    /// <summary>这一格这天能不能以文员表为准：格子能套用、系统这天有排班行，休息日记了正班的还要取得到本组班次。等价于 <see cref="ClerkUnavailable"/> 为 None。</summary>
    public bool CanUseClerk { get; set; }
    /// <summary>不能以文员为准的原因；能时为 None。</summary>
    public ClerkChoiceUnavailable ClerkUnavailable { get; set; }
    /// <summary>系统这天不上班、文员记了正班：以文员为准时一并给这个人这天排上本组平时的班（排班页可见，解除选择时一并撤掉）。</summary>
    public bool ClerkAddsWorkday { get; set; }
}
