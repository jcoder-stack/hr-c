using JcStack.Attendance.Directory;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using JcStack.Attendance.Request;
using Volo.Abp.ObjectExtending;

namespace JcStack.Attendance.Settings;

[Serializable]
public class AttendanceSettingsDto : ExtensibleObject
{
    public Guid? DefaultAttendanceGroupId { get; set; }

    [Range(1, 12)]
    public int ScheduleHorizonMonths { get; set; }

    /// <summary>是否启用地平线工作者的每日自动滚动；补足到哪一天由 ScheduleHorizonMonths 决定。</summary>
    public bool ScheduleHorizonAutoRoll { get; set; }

    [Range(1, 28)]
    public int PeriodStartDay { get; set; }

    [Range(60, 1440)]
    public int StandardWorkdayMinutes { get; set; }

    [Range(0, 12)]
    public int ScheduleWindowToleranceHours { get; set; }

    [Range(typeof(TimeSpan), "00:01:00", "23:59:00")]
    public TimeSpan HalfDaySplitTime { get; set; }

    /// <summary>补卡在所属周期结束后几天内提交才计入核算（按提交时间，不看审批何时通过），空即不设截止。</summary>
    [Range(0, 90)]
    public int? MakeupAcceptanceDays { get; set; }

    /// <summary>请假、外出、出差在所属周期结束后几天内提交才计入核算（按提交时间），空即不设截止。</summary>
    [Range(0, 90)]
    public int? RequestAcceptanceDays { get; set; }

    /// <summary>四张 HR 版式表导出：迟到分钟加早退分钟超过此值就折事假（门槛，分钟）；与折算天数都填了才生效，空即没有这条规则。</summary>
    [Range(1, int.MaxValue)]
    public int? HrReportLateEarlyPenaltyThresholdMinutes { get; set; }

    /// <summary>超过门槛时HR 版式表里折成事假的天数，空即没有这条规则。</summary>
    [Range(typeof(decimal), "0.01", "31")]
    public decimal? HrReportLateEarlyPenaltyDays { get; set; }

    /// <summary>HR 版式表折事假的第二档门槛（分钟）：累计超过它改折第二档天数；与第二档天数成对填且大于第一档门槛，空即只有一档。</summary>
    [Range(1, int.MaxValue)]
    public int? HrReportLateEarlyPenaltySecondThresholdMinutes { get; set; }

    /// <summary>超过第二档门槛时HR 版式表里折成事假的天数，须大于第一档天数，空即只有一档。</summary>
    [Range(typeof(decimal), "0.01", "31")]
    public decimal? HrReportLateEarlyPenaltySecondDays { get; set; }

    /// <summary>四张 HR 格式表的「补卡次数」是否含未补的缺卡（缺进卡加缺出卡）；关闭即只算已批的补卡。读取时总有值；更新时为空表示不改。</summary>
    public bool? HrReportMakeupCountIncludesMissingCards { get; set; }

    /// <summary>一线三张表是否填「全勤」：实际出勤(周一至周六) 不少于应出勤(周一至周五) 记「是」，否则「否」；关闭即留空。读取时总有值；更新时为空表示不改。</summary>
    public bool? HrReportFullAttendanceByWeekdayQuota { get; set; }

    /// <summary>花名册根部门（公司全称），空即不设根。读取时空为 null；更新时 null 表示不改，空串表示清除。</summary>
    [StringLength(AttendanceConsts.MaxNameLength)]
    public string? HrRosterRootDepartment { get; set; }

    /// <summary>入职当天是否不判迟到、早退、缺卡、旷工。读取时总有值；更新时为空表示不改。</summary>
    public bool? ExemptHireDate { get; set; }

    /// <summary>离职当天（每段任职的最后工作日）是否与入职当天同样不判异常、工时按到岗算满。读取时总有值；更新时为空表示不改。</summary>
    public bool? ExemptLeaveDate { get; set; }

    /// <summary>国家放假安排发布后是否自动填进当年还是空的默认日历。读取时总有值；更新时为空表示不改。</summary>
    public bool? HolidaysAutoFill { get; set; }

    /// <summary>员工月度页连续旷工达到几个工作日就提醒 HR 先确认是否已离职，空即不提醒。只是提示，不影响核算。</summary>
    [Range(1, 31)]
    public int? ConsecutiveAbsenceHintDays { get; set; }

    /// <summary>法定假是否计入应出勤与总出勤。读取时总有值；更新时为空表示不改。</summary>
    public bool? PublicHolidayCountsAsAttendance { get; set; }

    /// <summary>按上午 / 下午提的请假、出差，半天是否按当天班次的净工时对半切。读取时总有值；更新时为空表示不改。</summary>
    public bool? HalfDayByWorkMinutes { get; set; }

    /// <summary>固定多段班首段上班卡与末段下班卡都在时，中间缺的卡是否按班段边界补齐来算工时（缺卡照记）。读取时总有值；更新时为空表示不改。</summary>
    public bool? MultiSegmentWorkByOuterPunches { get; set; }

    /// <summary>固定班里有卡但缺了一头的班段（只有上班卡或下班卡一张），缺的那张是否按班段边界补齐来算工时（缺卡照记）。读取时总有值；更新时为空表示不改。</summary>
    public bool? SegmentWorkByOnePunch { get; set; }

    /// <summary>请假取整、起步多计的分钟让当天合计超过应出勤时，是否从工时里扣。读取时总有值；更新时为空表示不改。</summary>
    public bool? DeductRaisedLeaveFromWork { get; set; }

    /// <summary>月中入职、离职的人应出勤是否按整月给。读取时总有值；更新时为空表示不改。</summary>
    public bool? ScheduledDaysCoverWholePeriod { get; set; }

    /// <summary>应出勤是否按考勤组的标准规律数、不随个人调班变。读取时总有值；更新时为空表示不改。</summary>
    public bool? ScheduledDaysFollowGroupPattern { get; set; }

    /// <summary>算出勤的假别：照记请假、不算实际出勤，但计入总出勤。读取时总有值（可为空列表）；更新时为 null 表示不改，空列表表示请假都算缺勤。</summary>
    public List<LeaveType>? LeaveTypesCountedAsAttendance { get; set; }

    /// <summary>普工计时人员算出勤的假别；读写约定同 <see cref="LeaveTypesCountedAsAttendance"/>。</summary>
    public List<LeaveType>? LeaveTypesCountedAsAttendanceGeneralHourly { get; set; }

    /// <summary>普工计时人员周一至五那套总出勤算出勤的假别（HR 普工计时表的实际出勤(周一至周五)）；读写约定同 <see cref="LeaveTypesCountedAsAttendance"/>。</summary>
    public List<LeaveType>? LeaveTypesCountedAsAttendanceGeneralHourlyWeekday { get; set; }

    /// <summary>计时人员算出勤的假别；读写约定同 <see cref="LeaveTypesCountedAsAttendance"/>。</summary>
    public List<LeaveType>? LeaveTypesCountedAsAttendanceHourly { get; set; }

    /// <summary>计件人员算出勤的假别；读写约定同 <see cref="LeaveTypesCountedAsAttendance"/>。</summary>
    public List<LeaveType>? LeaveTypesCountedAsAttendancePiece { get; set; }

    /// <summary>周六出勤工时整天记加班的计薪方式。读取时总有值（可为空列表）；更新时为 null 表示不改，空列表表示没有人这样记。</summary>
    public List<PayType>? SaturdayOvertimePayTypes { get; set; }
}
