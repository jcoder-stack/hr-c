using System;
using System.Collections.Generic;
using JcStack.Attendance.Calculation;
using JcStack.Attendance.Correction;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class EmployeePeriodDayDto
{
    public DateOnly Date { get; set; }
    public DayKind Kind { get; set; }
    public string? ShiftName { get; set; }
    /// <summary>排班行的决定方式；按打卡匹配没匹配上的天为 <see cref="ScheduleDecidedBy.MatchPending"/>。</summary>
    public ScheduleDecidedBy? DecidedBy { get; set; }
    public bool Calculated { get; set; }
    public CalculatedReason CalculatedReason { get; set; }
    /// <summary>这一天的结果最后一次核算的时间，数字没变也会更新；前端据此判断后台重算是否已落地。未核算为 null。</summary>
    public DateTime? CalculatedAtUtc { get; set; }
    /// <summary>这一天按哪种核算方式算的；未核算为 null。全勤推定的日子不看打卡，界面据此说明。</summary>
    public SettlementMode? SettlementMode { get; set; }
    public List<PeriodDaySegmentDto> Segments { get; set; } = new();
    public int TotalWorkMinutes { get; set; }
    public int OvertimeMinutes { get; set; }
    /// <summary>系统算出加班时的来历；没统计加班或加班取自文员表时为空。</summary>
    public PeriodDayOvertimeDto? OvertimeDetail { get; set; }
    /// <summary>当天的加班核对；<see cref="OvertimeMinutes"/> 始终是系统按打卡算的数，计入月报的数看这里。</summary>
    public PeriodDayOvertimeReviewDto? OvertimeReview { get; set; }
    /// <summary>当天是「没排班有打卡」时才有：没排上班的那几张卡，以及与这几张卡一致的核对记录（为空即待处理）。与排班异常页同一判定。</summary>
    public PeriodDayOffScheduleDto? OffSchedule { get; set; }
    /// <summary>这天判旷工而企微没有日报、且还没处理时才有；与企微无打卡记录页同一判定。</summary>
    public PeriodDayWeComNoRecordDto? WeComNoRecord { get; set; }
    /// <summary>这天企微有、因没有日报而未写入系统的卡，租户本地时间；已封账的周期为空。</summary>
    public List<DateTime> UnwrittenPunchTimesLocal { get; set; } = new();
    public int LateMinutes { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public int AbsentMinutes { get; set; }
    public int LeaveMinutes { get; set; }
    public int OutingMinutes { get; set; }
    public int BusinessTripMinutes { get; set; }
    public int MakeupCount { get; set; }
    public AttendanceIssueFlags IssueFlags { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<string> Requests { get; set; } = new();
    /// <summary>核算实际采用的申请，按单拆开；未核算的日子为空。</summary>
    public List<PeriodDayAppliedRequestDto> AppliedRequests { get; set; } = new();
    /// <summary>套用豁免前的原算值；没有纠正时为空。</summary>
    public DayFiguresDto? RawFigures { get; set; }
    /// <summary>套用到这天的判定日结果。</summary>
    public Guid? CorrectionId { get; set; }
    /// <summary>这天是否套用了入职当天豁免。</summary>
    public bool HireDayExempt { get; set; }
    /// <summary>这天是否套用了离职当天豁免。</summary>
    public bool LeaveDayExempt { get; set; }
    /// <summary>覆盖这天的纠正记录，含已作废的，供留痕展示。</summary>
    public List<CorrectionDto> Corrections { get; set; } = new();
    /// <summary><see cref="Requests"/> 是核算实际采用的申请；这里是覆盖当天的全部申请，含未通过的上下文。</summary>
    public List<PeriodDayRequestDto> RequestDetails { get; set; } = new();
    public List<PeriodDayPunchDto> Punches { get; set; } = new();
    /// <summary>本地日期在前一天到后一天之间、又不在这天打卡窗口内的卡，含落在别的天窗口里的。核算不用，给 HR 看全这天前后的打卡，
    /// 如夜班下班卡晚于窗口末端、自由打卡跨零点时归到了别的天。</summary>
    public List<PeriodDayPunchDto> NearbyPunches { get; set; } = new();
    /// <summary>按实际打卡配对出的日 / 夜班；只有带打卡上下文的查询才有。</summary>
    public ActualShiftDto? ActualShift { get; set; }

    /// <summary>当天企微打卡导出里的所属规则名；没有观测时为 null。</summary>
    public string? WeComRuleName { get; set; }
    /// <summary>企微规则名匹配到的考勤组；规则名不认识时为 null（界面按不一致处理）。</summary>
    public Guid? WeComRuleGroupId { get; set; }
    /// <summary>当天生效的花名册来源分配的考勤组。</summary>
    public Guid? RosterGroupId { get; set; }
    public string? RosterGroupName { get; set; }
    /// <summary>员工在当月花名册上却没有花名册分配：花名册写的考勤组名在系统里找不到。</summary>
    public bool RosterGroupUnmatched { get; set; }
    /// <summary>未匹配时花名册写的原文；只有最新花名册月份拿得到。</summary>
    public string? RosterGroupRawName { get; set; }
    /// <summary>当天排班实际使用的考勤组与来源（取自排班行）。</summary>
    public Guid? AssignedGroupId { get; set; }
    public string? AssignedGroupName { get; set; }
    public AssignmentSource? AssignedSource { get; set; }
}

/// <summary>某天的「没排班有打卡」：<see cref="Review"/> 为空是待处理，非空是已核对不改。</summary>
[Serializable]
public class PeriodDayOffScheduleDto
{
    /// <summary>没排上班的卡，租户本地时间。</summary>
    public List<DateTime> PunchTimesLocal { get; set; } = new();
    public OffScheduleReviewDto? Review { get; set; }
}
