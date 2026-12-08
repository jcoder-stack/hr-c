using JcStack.Attendance.Import;
using JcStack.Attendance.Localization;
using Volo.Abp.Localization;
using Volo.Abp.Settings;

namespace JcStack.Attendance.Settings;

public class AttendanceSettingDefinitionProvider : SettingDefinitionProvider
{
    public override void Define(ISettingDefinitionContext context)
    {
        context.Add(new SettingDefinition(AttendanceSettings.DefaultAttendanceGroupId, "", L("Setting:DefaultAttendanceGroupId"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.ScheduleHorizonMonths, "3", L("Setting:ScheduleHorizonMonths"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.ScheduleHorizonAutoRoll, "true", L("Setting:ScheduleHorizonAutoRoll"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.PeriodStartDay, "1", L("Setting:PeriodStartDay"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.StandardWorkdayMinutes, "480", L("Setting:StandardWorkdayMinutes"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.ScheduleWindowToleranceHours, "4", L("Setting:ScheduleWindowToleranceHours"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.LastChangedAtUtc, null, L("Setting:LastChangedAtUtc"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.ImportLeaveTypeMap, LeaveTypeMap.Serialize(LeaveTypeMap.Default), L("Setting:ImportLeaveTypeMap"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.ImportHrRosterRootDepartment, null, L("Setting:ImportHrRosterRootDepartment"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcHalfDaySplitTime, "12:00:00", L("Setting:CalcHalfDaySplitTime"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcHalfDayByWorkMinutes, "false", L("Setting:CalcHalfDayByWorkMinutes"), isVisibleToClients: false));
        // 缺卡的段要不要照算工时由业务方定，默认不算
        context.Add(new SettingDefinition(AttendanceSettings.CalcMultiSegmentWorkByOuterPunches, "false", L("Setting:CalcMultiSegmentWorkByOuterPunches"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcSegmentWorkByOnePunch, "false", L("Setting:CalcSegmentWorkByOnePunch"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcDeductRaisedLeaveFromWork, "false", L("Setting:CalcDeductRaisedLeaveFromWork"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcMakeupAcceptanceDays, null, L("Setting:CalcMakeupAcceptanceDays"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcRequestAcceptanceDays, null, L("Setting:CalcRequestAcceptanceDays"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.HrReportLateEarlyPenaltyThresholdMinutes, null, L("Setting:HrReportLateEarlyPenaltyThresholdMinutes"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.HrReportLateEarlyPenaltyDays, null, L("Setting:HrReportLateEarlyPenaltyDays"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.HrReportLateEarlyPenaltySecondThresholdMinutes, null, L("Setting:HrReportLateEarlyPenaltySecondThresholdMinutes"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.HrReportLateEarlyPenaltySecondDays, null, L("Setting:HrReportLateEarlyPenaltySecondDays"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.HrReportMakeupCountIncludesMissingCards, "false", L("Setting:HrReportMakeupCountIncludesMissingCards"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.HrReportFullAttendanceByWeekdayQuota, "false", L("Setting:HrReportFullAttendanceByWeekdayQuota"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcExemptHireDate, "true", L("Setting:CalcExemptHireDate"), isVisibleToClients: false));
        // 离职当天照常判旷工是 HR 定的口径，豁免由业务方需要时再开
        context.Add(new SettingDefinition(AttendanceSettings.CalcExemptLeaveDate, "false", L("Setting:CalcExemptLeaveDate"), isVisibleToClients: false));
        // 哪些不上班的日子照算出勤由业务方定，默认都不算
        context.Add(new SettingDefinition(AttendanceSettings.CalcPublicHolidayCountsAsAttendance, "false", L("Setting:CalcPublicHolidayCountsAsAttendance"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcScheduledDaysCoverWholePeriod, "false", L("Setting:CalcScheduledDaysCoverWholePeriod"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcScheduledDaysFollowGroupPattern, "false", L("Setting:CalcScheduledDaysFollowGroupPattern"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcLeaveTypesCountedAsAttendance, "", L("Setting:CalcLeaveTypesCountedAsAttendance"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceGeneralHourly, "", L("Setting:CalcLeaveTypesCountedAsAttendanceGeneralHourly"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceGeneralHourlyWeekday, "", L("Setting:CalcLeaveTypesCountedAsAttendanceGeneralHourlyWeekday"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcLeaveTypesCountedAsAttendanceHourly, "", L("Setting:CalcLeaveTypesCountedAsAttendanceHourly"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.CalcLeaveTypesCountedAsAttendancePiece, "", L("Setting:CalcLeaveTypesCountedAsAttendancePiece"), isVisibleToClients: false));
        // 哪些计薪方式的周六记加班由业务方定，默认没有
        context.Add(new SettingDefinition(AttendanceSettings.CalcSaturdayOvertimePayTypes, "", L("Setting:CalcSaturdayOvertimePayTypes"), isVisibleToClients: false));
        // 默认 zh-CN：本系统面向中国大陆的考勤。它是法域不是界面语言，切换界面语言不该换掉节假日
        context.Add(new SettingDefinition(AttendanceSettings.HolidayRegion, "zh-CN", L("Setting:HolidayRegion"), isVisibleToClients: false));
        // 默认开启由用户定（2026-10-05「默认采用国家安排」）：它只往空日历里填，是便利不是判罚，关掉即回到纯手工维护
        context.Add(new SettingDefinition(AttendanceSettings.HolidaysAutoFill, "true", L("Setting:HolidaysAutoFill"), isVisibleToClients: false));
        // 默认 3 天由用户定（2026-11-20）：它只是页面提醒、不改任何数字；员工月度页要读，故对客户端可见
        context.Add(new SettingDefinition(AttendanceSettings.HintConsecutiveAbsenceDays, "3", L("Setting:HintConsecutiveAbsenceDays"), isVisibleToClients: true));
        context.Add(new SettingDefinition(AttendanceSettings.OvertimeMachineMonthlyTargetHours, null, L("Setting:OvertimeMachineMonthlyTargetHours"), isVisibleToClients: false));

        // 企微考勤同步的连接信息与起始日期由管理员配置，没有默认值；缺任一项即视为不可用
        context.Add(new SettingDefinition(AttendanceSettings.WeComCorpId, null, L("Setting:WeComCorpId"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.WeComAppSecret, null, L("Setting:WeComAppSecret"), isVisibleToClients: false, isEncrypted: true));
        context.Add(new SettingDefinition(AttendanceSettings.WeComSyncFrom, null, L("Setting:WeComSyncFrom"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.WeComPunchSyncedUntilUtc, null, L("Setting:WeComPunchSyncedUntilUtc"), isVisibleToClients: false));
        context.Add(new SettingDefinition(AttendanceSettings.WeComApprovalSyncedUntilUtc, null, L("Setting:WeComApprovalSyncedUntilUtc"), isVisibleToClients: false));
        // 控件 ID 因企业而异，没有映射就不取这些字段
        context.Add(new SettingDefinition(AttendanceSettings.WeComApprovalFields, "", L("Setting:WeComApprovalFields"), isVisibleToClients: false));
        // 默认前后各 1 个月由用户定（2026-11-06）：假勤有跨月的单，也有当月的单下月才通过
        context.Add(new SettingDefinition(AttendanceSettings.WeComApprovalMonthsAround, "1", L("Setting:WeComApprovalMonthsAround"), isVisibleToClients: false));
        // 同步完会重算整个周期、改动 HR 正在看的数字，所以没有默认时间点：不填就不自动同步
        context.Add(new SettingDefinition(AttendanceSettings.WeComAutoSyncTimes, null, L("Setting:WeComAutoSyncTimes"), isVisibleToClients: false));
        // 哪个月起改按企微规则定组是业务方的决定，没有默认值：不填就是有企微规则的日子都按它定组
        context.Add(new SettingDefinition(AttendanceSettings.WeComRuleAssignmentFrom, null, L("Setting:WeComRuleAssignmentFrom"), isVisibleToClients: false));
    }

    private static LocalizableString L(string name)
    {
        return LocalizableString.Create<AttendanceResource>(name);
    }
}
