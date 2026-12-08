namespace JcStack.Attendance.Settings;

public static class AttendanceSettings
{
    public const string GroupName = "Attendance";

    public const string DefaultAttendanceGroupId = GroupName + ".DefaultAttendanceGroupId";
    public const string ScheduleHorizonMonths = GroupName + ".ScheduleHorizonMonths";
    public const string ScheduleHorizonAutoRoll = GroupName + ".ScheduleHorizonAutoRoll";
    public const string PeriodStartDay = GroupName + ".PeriodStartDay";
    public const string StandardWorkdayMinutes = GroupName + ".StandardWorkdayMinutes";
    public const string ScheduleWindowToleranceHours = GroupName + ".ScheduleWindowToleranceHours";
    /// <summary>租户设置最近一次保存的时间（ISO 8601）；设置不是实体、没有审计列，靠它参与配置变更比较。</summary>
    public const string LastChangedAtUtc = GroupName + ".LastChangedAtUtc";
    public const string ImportLeaveTypeMap = GroupName + ".Import.LeaveTypeMap";
    /// <summary>花名册没有公司层级；这里填公司全称，导入时所有一级部门挂到同名根部门下，空即不设根。</summary>
    public const string ImportHrRosterRootDepartment = GroupName + ".Import.HrRosterRootDepartment";
    public const string CalcHalfDaySplitTime = GroupName + ".Calc.HalfDaySplitTime";
    /// <summary>按上午 / 下午提的请假、出差，半天是否按当天班次的净工时对半切；不设即按 <see cref="CalcHalfDaySplitTime"/> 与段间空档切。</summary>
    public const string CalcHalfDayByWorkMinutes = GroupName + ".Calc.HalfDayByWorkMinutes";
    /// <summary>固定多段班首段上班卡与末段下班卡都在时，中间缺的卡是否按班段边界补齐来算工时（缺卡照记）；不设即缺卡的段不计工时。</summary>
    public const string CalcMultiSegmentWorkByOuterPunches = GroupName + ".Calc.MultiSegmentWorkByOuterPunches";
    /// <summary>固定班里有卡但缺了一头的班段，缺的那张是否按班段边界补齐来算工时（缺卡照记）；不设即缺卡的段不计工时。</summary>
    public const string CalcSegmentWorkByOnePunch = GroupName + ".Calc.SegmentWorkByOnePunch";
    /// <summary>请假取整、起步多计的分钟让当天合计超过应出勤时，从工时里扣。</summary>
    public const string CalcDeductRaisedLeaveFromWork = GroupName + ".Calc.DeductRaisedLeaveFromWork";
    /// <summary>补卡在所属周期结束后几天内提交才计入核算，空即不设截止。</summary>
    public const string CalcMakeupAcceptanceDays = GroupName + ".Calc.MakeupAcceptanceDays";
    /// <summary>请假、外出、出差在所属周期结束后几天内提交才计入核算，空即不设截止。</summary>
    public const string CalcRequestAcceptanceDays = GroupName + ".Calc.RequestAcceptanceDays";
    /// <summary>四张 HR 版式表导出：当月迟到分钟与早退分钟之和超过此值就折事假；与 <see cref="HrReportLateEarlyPenaltyDays"/> 都填了才生效，空即没有这条规则。</summary>
    public const string HrReportLateEarlyPenaltyThresholdMinutes = GroupName + ".HrReport.LateEarlyPenaltyThresholdMinutes";
    /// <summary>超过门槛时HR 版式表里折成事假的天数，空即没有这条规则。</summary>
    public const string HrReportLateEarlyPenaltyDays = GroupName + ".HrReport.LateEarlyPenaltyDays";
    /// <summary>HR 版式表折事假的第二档门槛（分钟）：累计超过它改折 <see cref="HrReportLateEarlyPenaltySecondDays"/> 天；与第二档天数成对填，空即只有一档。</summary>
    public const string HrReportLateEarlyPenaltySecondThresholdMinutes = GroupName + ".HrReport.LateEarlyPenaltySecondThresholdMinutes";
    /// <summary>超过第二档门槛时HR 版式表里折成事假的天数，空即只有一档。</summary>
    public const string HrReportLateEarlyPenaltySecondDays = GroupName + ".HrReport.LateEarlyPenaltySecondDays";
    /// <summary>四张 HR 格式表的「补卡次数」是否含未补的缺卡（缺进卡加缺出卡）；不设即只算已批的补卡。</summary>
    public const string HrReportMakeupCountIncludesMissingCards = GroupName + ".HrReport.MakeupCountIncludesMissingCards";
    /// <summary>一线三张表是否填「全勤」：实际出勤(周一至周六) 不少于应出勤(周一至周五) 记「是」；不设即留空。</summary>
    public const string HrReportFullAttendanceByWeekdayQuota = GroupName + ".HrReport.FullAttendanceByWeekdayQuota";
    /// <summary>入职当天是否不判迟到、早退、缺卡、旷工。出处见 README「核算口径速览」。</summary>
    public const string CalcExemptHireDate = GroupName + ".Calc.ExemptHireDate";
    /// <summary>离职当天（每段任职的最后工作日）是否与入职当天同样处理：不判异常、正班工时按到岗算满；不设即照常判。</summary>
    public const string CalcExemptLeaveDate = GroupName + ".Calc.ExemptLeaveDate";
    /// <summary>法定假是否计入应出勤与总出勤；不设即不计入。</summary>
    public const string CalcPublicHolidayCountsAsAttendance = GroupName + ".Calc.PublicHolidayCountsAsAttendance";
    /// <summary>月中入职、离职的人，应出勤是否按整月给（不在职的日子按本人考勤组的规律补足并计入缺勤）；不设即只算在职期间。</summary>
    public const string CalcScheduledDaysCoverWholePeriod = GroupName + ".Calc.ScheduledDaysCoverWholePeriod";
    /// <summary>应出勤是否按考勤组的标准规律数、不随个人调班变；不设即按个人实际排班。</summary>
    public const string CalcScheduledDaysFollowGroupPattern = GroupName + ".Calc.ScheduledDaysFollowGroupPattern";
    /// <summary>算出勤的假别（逗号分隔的 LeaveType 名称）：这些假照记请假、不算实际出勤，但计入总出勤、不算缺勤；空即请假都算缺勤。</summary>
    public const string CalcLeaveTypesCountedAsAttendance = GroupName + ".Calc.LeaveTypesCountedAsAttendance";
    /// <summary>同上，普工计时人员用；空即请假都算缺勤。</summary>
    public const string CalcLeaveTypesCountedAsAttendanceGeneralHourly = GroupName + ".Calc.LeaveTypesCountedAsAttendance.GeneralHourly";

    /// <summary>普工计时周一至五那套总出勤算出勤的假别；空即周一至五的请假都不算出勤。</summary>
    public const string CalcLeaveTypesCountedAsAttendanceGeneralHourlyWeekday = GroupName + ".Calc.LeaveTypesCountedAsAttendance.GeneralHourlyWeekday";
    /// <summary>同上，计时人员用。</summary>
    public const string CalcLeaveTypesCountedAsAttendanceHourly = GroupName + ".Calc.LeaveTypesCountedAsAttendance.Hourly";
    /// <summary>同上，计件人员用。</summary>
    public const string CalcLeaveTypesCountedAsAttendancePiece = GroupName + ".Calc.LeaveTypesCountedAsAttendance.Piece";

    /// <summary>周六出勤工时整天记加班的计薪方式（逗号分隔的 PayType 名称）；空即没有人这样记。</summary>
    public const string CalcSaturdayOvertimePayTypes = GroupName + ".Calc.SaturdayOvertimePayTypes";

    /// <summary>法定节假日按哪个法域取。**不跟界面语言走**——HR 把界面切成英文，
    /// 公司适用的仍是同一套节假日。</summary>
    public const string HolidayRegion = GroupName + ".Holidays.Region";
    /// <summary>国家放假安排发布后，是否自动填进那一年还是空的默认日历；已有条目或排除记录的日历不会被写。</summary>
    public const string HolidaysAutoFill = GroupName + ".Holidays.AutoFill";

    /// <summary>员工月度页：连续旷工达到几个工作日就提醒 HR 先确认是否已离职；空即不提醒。只是提示，不影响核算。</summary>
    public const string HintConsecutiveAbsenceDays = GroupName + ".Hint.ConsecutiveAbsenceDays";
    /// <summary>弹性时长每月目标时长（小时），空即没有目标；只用于导出。</summary>
    public const string OvertimeMachineMonthlyTargetHours = GroupName + ".OvertimeMachine.MonthlyTargetHours";

    public const string WeComCorpId = GroupName + ".WeCom.CorpId";
    /// <summary>企微考勤应用的密钥，加密存储。</summary>
    public const string WeComAppSecret = GroupName + ".WeCom.AppSecret";
    /// <summary>企微同步的起始日期（yyyy-MM-dd），此前的数据不经接口拉取。</summary>
    public const string WeComSyncFrom = GroupName + ".WeCom.SyncFrom";
    /// <summary>内部：打卡已同步到的时刻（UTC，ISO 8601），空即尚未同步过。</summary>
    public const string WeComPunchSyncedUntilUtc = GroupName + ".WeCom.PunchSyncedUntilUtc";
    /// <summary>内部：审批已同步到的时刻（UTC，ISO 8601），空即尚未同步过；审批列表据它回补同步停摆期间提交的单。</summary>
    public const string WeComApprovalSyncedUntilUtc = GroupName + ".WeCom.ApprovalSyncedUntilUtc";
    /// <summary>各类审批单的文字 / 单选控件 ID 与字段的对应（JSON），为空即不从接口取这些字段。</summary>
    public const string WeComApprovalFields = GroupName + ".WeCom.ApprovalFields";
    /// <summary>周期全量同步的假勤范围：周期前后各几个月（整数，0 为只同步当月）。按人同步不看它。</summary>
    public const string WeComApprovalMonthsAround = GroupName + ".WeCom.ApprovalMonthsAround";
    /// <summary>每天自动同步企微的时间点，逗号分隔的 HH:mm（租户时区）；为空即不自动同步。</summary>
    public const string WeComAutoSyncTimes = GroupName + ".WeCom.AutoSyncTimes";
    /// <summary>企微规则分配从哪天起生成（yyyy-MM-dd）；为空即不限制。这天以前只按花名册等其他来源定组。</summary>
    public const string WeComRuleAssignmentFrom = GroupName + ".WeCom.RuleAssignmentFrom";
}
