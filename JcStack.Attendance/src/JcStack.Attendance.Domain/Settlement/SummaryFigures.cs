namespace JcStack.Attendance.Settlement;

/// <summary>一人一周期汇总出的全部标量数字；既是 <see cref="SummaryResult"/> 的产出，也是 <see cref="EmployeePeriodSummary"/> 的存储形态。</summary>
public sealed record SummaryFigures(
    int ScheduledDays,
    int CalculatedDays,
    int IssueDays,
    int TotalWorkMinutes,
    int AbsentMinutes,
    decimal AbsentDays,
    int LeaveMinutes,
    decimal LeaveDays,
    int OutingMinutes,
    decimal OutingDays,
    int BusinessTripMinutes,
    decimal BusinessTripDays,
    decimal ActualWorkDays,
    int LateCount,
    int LateMinutes,
    int EarlyLeaveCount,
    int EarlyLeaveMinutes,
    int MissingCheckInCount,
    int MissingCheckOutCount,
    int OvertimeMinutes,
    int MakeupCount,
    int ShiftMismatchPendingDays,
    /// <summary>计入应出勤与总出勤的法定假天数；没开「法定假计入出勤」时为 0。</summary>
    int PublicHolidayDays,
    /// <summary>请假里算出勤的天数（设置里选中的假别）：不含在实际出勤里，计入总出勤。</summary>
    decimal CreditedLeaveDays,
    /// <summary>周期内不在职、按本人考勤组规律本该出勤的天数（开了法定假计入出勤时含其中的法定假）；计入应出勤与已核算，不计出勤，所以落在缺勤里。
    /// 没开「入离职当月应出勤按整月」时为 0。</summary>
    int NotEmployedDays,
    /// <summary>个人调班让排班比考勤组标准规律少（正数）或多（负数）出来的应出勤天数；已加回应出勤与已核算，使应出勤等于按标准规律的天数。
    /// 没开「应出勤按考勤组标准规律」时为 0。</summary>
    int ScheduleAdjustmentDays,
    /// <summary>排成「调休（算出勤）」的天数：不上班，计入应出勤、已核算与总出勤，不计入实际出勤。</summary>
    int PaidRestDays,
    /// <summary>应出勤里落在周一至五的部分；一线工资表要「周一至五」「周一至六」两套数。</summary>
    int WeekdayScheduledDays,
    /// <summary>实际出勤里落在周一至五的部分。</summary>
    decimal WeekdayActualWorkDays,
    /// <summary>总出勤里落在周一至五的部分。</summary>
    decimal WeekdayTotalAttendanceDays,
    /// <summary>加班里日期落在周一至五的部分；与周六、周日两项合起来等于 <see cref="OvertimeMinutes"/>。</summary>
    int WeekdayOvertimeMinutes = 0,
    int SaturdayOvertimeMinutes = 0,
    int SundayOvertimeMinutes = 0)
{
    /// <summary>总出勤：实际出勤加上照算出勤的法定假、请假与调休；应出勤减去它即缺勤。</summary>
    public decimal TotalAttendanceDays => ActualWorkDays + PublicHolidayDays + CreditedLeaveDays + PaidRestDays;
    /// <summary>缺勤：应出勤里没有计入总出勤的天数（旷工、不算出勤的请假、待处理、还没核算与不在职的日子）。</summary>
    public decimal AbsenceDays => ScheduledDays - TotalAttendanceDays;

    public static readonly SummaryFigures Empty = new(0, 0, 0, 0, 0, 0m, 0, 0m, 0, 0m, 0, 0m, 0m, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0m, 0, 0, 0, 0, 0m, 0m);
}
