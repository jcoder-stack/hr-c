using System;
using System.Collections.Generic;
using JcStack.Attendance.Directory;
using JcStack.Attendance.Policy;
using Volo.Abp.Application.Dtos;

namespace JcStack.Attendance.Settlement;

[Serializable]
public class EmployeePeriodSummaryDto : EntityDto<Guid>
{
    public Guid PeriodId { get; set; }
    public Guid EmployeeId { get; set; }
    public string? EmployeeNo { get; set; }
    public string EmployeeName { get; set; } = null!;
    public string? WeComAccount { get; set; }
    /// <summary>汇总时的部门名快照；封账月份显示的是那个月的部门，而不是今天的。</summary>
    public string? DepartmentName { get; set; }
    /// <summary>汇总时的考勤组名快照，周期内换过组时取覆盖天数最多的那个组。</summary>
    public string? AttendanceGroupName { get; set; }
    public int ScheduledDays { get; set; }
    public int CalculatedDays { get; set; }
    public int IssueDays { get; set; }
    /// <summary>班次与打卡不符、尚未被确认的天数；已计入应出勤的核算天数，但出勤/旷工尚未判定，核实前不能当作全勤。</summary>
    public int ShiftMismatchPendingDays { get; set; }
    /// <summary>没排班却打了卡的天数（休息日、节假日或没有排班），与排班异常页同一判定，待处理与已核对不改的都算；只是信息，不计入出勤。读取时现算，不随汇总落库。</summary>
    public int OffSchedulePunchDays { get; set; }
    public int TotalWorkMinutes { get; set; }
    public int AbsentMinutes { get; set; }
    public decimal AbsentDays { get; set; }
    public int LeaveMinutes { get; set; }
    public decimal LeaveDays { get; set; }
    public int OutingMinutes { get; set; }
    public decimal OutingDays { get; set; }
    public int BusinessTripMinutes { get; set; }
    public decimal BusinessTripDays { get; set; }
    public decimal ActualWorkDays { get; set; }
    /// <summary>计入应出勤、已核算与总出勤的法定假天数；没开「法定假计入出勤」时为 0。</summary>
    public int PublicHolidayDays { get; set; }
    /// <summary>请假里算出勤的天数（设置里选中的假别）：不含在实际出勤里，计入总出勤。</summary>
    public decimal CreditedLeaveDays { get; set; }
    /// <summary>总出勤 = 实际出勤 + 法定假 + 调休算出勤 + 算出勤的请假；应出勤减去它即缺勤。</summary>
    public decimal TotalAttendanceDays { get; set; }
    /// <summary>周一至周五的应出勤天数；计时、计件类的报表另列周内口径。</summary>
    public int WeekdayScheduledDays { get; set; }
    /// <summary>周一至周五的实际出勤天数。</summary>
    public decimal WeekdayActualWorkDays { get; set; }
    /// <summary>周一至周五的总出勤天数。</summary>
    public decimal WeekdayTotalAttendanceDays { get; set; }
    /// <summary>加班里日期落在周一至五的部分；与周六、周日两项合起来等于 OvertimeMinutes。</summary>
    public int WeekdayOvertimeMinutes { get; set; }
    public int SaturdayOvertimeMinutes { get; set; }
    public int SundayOvertimeMinutes { get; set; }
    /// <summary>汇总当时本人的计薪方式；花名册未标记为空。</summary>
    public PayType? PayType { get; set; }
    /// <summary>汇总当时本人的劳动关系主体；花名册未填为空。</summary>
    public string? LaborEntity { get; set; }
    /// <summary>周期内不在职、按本人考勤组规律本该出勤的天数；已计入应出勤与已核算，不计出勤。没开「入离职当月应出勤按整月」时为 0。</summary>
    public int NotEmployedDays { get; set; }
    /// <summary>个人调班让排班比考勤组标准规律少（正数）或多（负数）出来的应出勤天数；已加回应出勤。没开「应出勤按考勤组标准规律」时为 0。</summary>
    public int ScheduleAdjustmentDays { get; set; }
    /// <summary>排成「调休（算出勤）」的天数：不上班，计入应出勤、已核算与总出勤，不计入实际出勤。</summary>
    public int PaidRestDays { get; set; }
    public int LateCount { get; set; }
    public int LateMinutes { get; set; }
    public int EarlyLeaveCount { get; set; }
    public int EarlyLeaveMinutes { get; set; }
    public int MissingCheckInCount { get; set; }
    public int MissingCheckOutCount { get; set; }
    public int MakeupCount { get; set; }
    public int OvertimeMinutes { get; set; }
    /// <summary>Manual 时其余数字一律为零，前端显示「人工核算」而不是 0。</summary>
    public SettlementMode SettlementMode { get; set; }
    public List<LeaveByTypeDto> LeaveByType { get; set; } = new();
    /// <summary>个人页数字卡按 HR 版式表算的出勤数；只在单人视图给，列表与人工核算的人为空。</summary>
    public EmployeeReportFiguresDto? ReportFigures { get; set; }
    /// <summary>列表页恒为 true：分页只读落库快照；单人视图仅已封账周期读落库快照，Open/Reopened 一律现算并置为 false。</summary>
    public bool IsSnapshot { get; set; } = true;
}
