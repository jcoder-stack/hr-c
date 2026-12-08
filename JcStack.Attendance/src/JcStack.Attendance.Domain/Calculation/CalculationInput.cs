using System;
using System.Collections.Generic;
using JcStack.Attendance.Policy;
using JcStack.Attendance.Punch;
using JcStack.Attendance.Request;
using JcStack.Attendance.Schedule;

namespace JcStack.Attendance.Calculation;

/// <summary><paramref name="VoidedPunchIds"/> 与 <paramref name="Excusal"/> 来自 HR 的人工纠正：前者在归段前剔卡，后者在算完之后清掉被豁免的标志。
/// <paramref name="ApprovedMakeupMinutes"/> / <paramref name="UnapprovedMakeupMinutes"/> 是该员工补卡审批按分钟分好的两组，打卡与补卡只按分钟对。
/// <paramref name="StrayPunchIds"/> / <paramref name="CheckInOfCheckOut"/> 来自 <see cref="PunchPairingFacts"/>，只用于判班次与打卡不符，不改按位置挑卡。
/// <paramref name="StatedChosenLeaveIds"/> 是 HR 在假勤对比里确认以企微时长为准、且企微时长没再变过的请假单。
/// <paramref name="ClerkOverride"/> 是 HR 在一线人员对账里选了以文员表为准的那一格，最后套用，盖过按打卡算出的结果。
/// <paramref name="OvertimeTemplateShift"/> 是非工作日拿来套算加班的本组平时班次；取不到时为空。
/// <paramref name="MultiSegmentWorkByOuterPunches"/> 是租户设置：固定多段班首段上班卡与末段下班卡都在时，中间缺的卡按班段边界补齐来算工时，缺卡照记。
/// <paramref name="SegmentWorkByOnePunch"/> 是租户设置：固定班里只有上班卡或下班卡一张的班段，缺的那张按班段边界补齐来算工时，缺卡照记；一张卡都没有的班段不补。
/// <paramref name="WholeDayOvertime"/> 为真时这个排班工作日的在岗工时整天记加班、正班为 0（按计薪方式配的「周六出勤工时记加班」）；所在组没开加班统计时不起作用。
/// <paramref name="DeductRaisedLeaveFromWork"/> 是租户设置：请假取整、起步多计的分钟让当天合计超过应出勤时，从工时里扣。</summary>
public sealed record CalculationInput(
    EmployeeDaySchedule Schedule, Shift? Shift, AttendanceGroup? Group,
    IReadOnlyList<PunchRecord> Punches,
    IReadOnlyList<LeaveRequest> Leaves, IReadOnlyList<OutingRequest> Outings, IReadOnlyList<BusinessTripRequest> Trips,
    IReadOnlyDictionary<LeaveType, LeaveRule> LeaveRules, DurationPolicy? OutingPolicy, DurationPolicy? TripPolicy,
    TimeSpan HalfDaySplitTime, int StandardWorkdayMinutes, TimeZoneInfo TenantTimeZone,
    IReadOnlySet<Guid>? ExpiredMakeupPunchIds = null,
    IReadOnlySet<Guid>? VoidedPunchIds = null,
    AttendanceIssueFlags? Excusal = null,
    int ExpiredRequestCount = 0,
    IReadOnlySet<DateTime>? ApprovedMakeupMinutes = null,
    IReadOnlySet<DateTime>? UnapprovedMakeupMinutes = null,
    bool HireDayExempt = false,
    bool LeaveDayExempt = false,
    IReadOnlyDictionary<Guid, PunchType>? MakeupPunchSides = null,
    bool ScheduleConfirmed = false,
    IReadOnlySet<Guid>? StrayPunchIds = null,
    IReadOnlyDictionary<Guid, Guid>? CheckInOfCheckOut = null,
    IReadOnlySet<Guid>? StatedChosenLeaveIds = null,
    ClerkDayOverride? ClerkOverride = null,
    Shift? OvertimeTemplateShift = null,
    bool HalfDayByWorkMinutes = false,
    bool MultiSegmentWorkByOuterPunches = false,
    bool SegmentWorkByOnePunch = false,
    bool WholeDayOvertime = false,
    bool DeductRaisedLeaveFromWork = false)
{
    /// <summary>入职或离职当天豁免：两者处理相同，只是标注分开。</summary>
    public bool EmploymentBoundaryExempt => HireDayExempt || LeaveDayExempt;
}
