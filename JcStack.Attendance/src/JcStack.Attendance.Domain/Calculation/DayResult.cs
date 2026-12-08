using System;
using System.Collections.Generic;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Request;

namespace JcStack.Attendance.Calculation;

public static class WarningCodes
{
    public const string NoShift = "NoShift";
    public const string UnusedPunches = "UnusedPunches";
    public const string RequestOutsideShift = "RequestOutsideShift";
    public const string PolicyMissing = "PolicyMissing";
    public const string GroupMissing = "GroupMissing";
    public const string RequestOverlap = "RequestOverlap";
    public const string RequestKindOverlap = "RequestKindOverlap";
    public const string MakeupExpired = "MakeupExpired";
    public const string RequestExpired = "RequestExpired";
    public const string PunchVoided = "PunchVoided";
    public const string MakeupNotApproved = "MakeupNotApproved";
    public const string OvertimeMakeup = "OvertimeMakeup";
    public const string CalibrationSuperseded = "CalibrationSuperseded";
    public const string MakeupSideMismatch = "MakeupSideMismatch";
    public const string ReversedPunchUnpaired = "ReversedPunchUnpaired";
    public const string OvertimeStartMissing = "OvertimeStartMissing";
    public const string OvertimeTemplateMissing = "OvertimeTemplateMissing";
    public const string OvertimeUnpaired = "OvertimeUnpaired";
    public const string OvertimePartlyUnpaired = "OvertimePartlyUnpaired";
    public const string FreeShiftCrossDayLeave = "FreeShiftCrossDayLeave";
    public const string RaisedLeaveDeducted = "RaisedLeaveDeducted";
}

/// <summary>ArrivalDelay/DepartureAdvance 永远记录原始差值供审计；Late/EarlyLeave 只在判定为迟到/早退时非 0；AbsentMinutes 为该段折算或整段旷工的分钟。</summary>
public sealed record SegmentOutcome(int Index, DateTime PlannedStartUtc, DateTime PlannedEndUtc, DateTime ExpectedStartUtc, DateTime ExpectedEndUtc,
    DateTime? CheckInUtc, DateTime? CheckOutUtc, int WorkMinutes, int ArrivalDelayMinutes, int DepartureAdvanceMinutes,
    int LateMinutes, int EarlyLeaveMinutes, int AbsentMinutes, AttendanceIssueFlags Flags);

/// <param name="ChainMinutes">这张是几张相连请假中起步的那张时，整串在班内的分钟；其余情况为空。</param>
/// <param name="FragmentedTime">按时刻申请的请假，开始或结束时刻落在班内、不在整点半点也不在班次分界上。</param>
public sealed record AppliedRequestOutcome(AppliedRequestKind Kind, Guid RequestId, LeaveType? LeaveType, int RawMinutes, int EffectiveMinutes, int? ChainMinutes = null, bool FragmentedTime = false, bool StatedPreferred = false, int? SystemMinutes = null, int OutsideShiftMinutes = 0);

public sealed record WarningOutcome(string Code, string Message);

/// <summary><paramref name="RawFigures"/> 仅在套用了豁免时非空，留着原算值供页面对照与事后追查。<paramref name="Mode"/> 是这一天按哪种核算方式算的，落进日结果供月汇总区分。
/// <paramref name="HireDayExempt"/> / <paramref name="LeaveDayExempt"/> 标注这天是否套用了入职 / 离职当天豁免，不论是否真的清掉了标志。
/// <paramref name="Shift"/> 是这天核算采用的班次上下班时段（弹性班已按到岗顺延），只供解释核算依据，不落库。
/// <paramref name="Overtime"/> 是系统算出加班时的来历；没统计加班或加班取自文员表时为空。</summary>
public sealed record DayResult(DayFigures Figures, IReadOnlyList<SegmentOutcome> Segments, IReadOnlyList<AppliedRequestOutcome> AppliedRequests, IReadOnlyList<WarningOutcome> Warnings,
    DayFigures? RawFigures = null, SettlementMode Mode = SettlementMode.System, bool HireDayExempt = false, UtcInterval? Shift = null, OvertimeDetail? Overtime = null,
    bool LeaveDayExempt = false)
{
    public static DayResult Empty(int punchCount, IReadOnlyList<WarningOutcome> warnings, IReadOnlyList<AppliedRequestOutcome> applied, int leaveMinutes)
        => new(DayFigures.Empty with { PunchCount = punchCount, LeaveMinutes = leaveMinutes }, Array.Empty<SegmentOutcome>(), applied, warnings);
}
