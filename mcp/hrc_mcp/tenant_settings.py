"""模块设置（租户设置）的字段表：查配置与 settings_update 共用一份，字段名与分块照【配置】→【模块设置】页。
这里只有字段的名字、类型与「改了怎么生效」，不含任何业务默认值——值一律实时读后端。"""
from dataclasses import dataclass

RECALC = "要重算受影响的月份才生效"
SUMMARIZE = "重新汇总即可生效，不用重算"
RESCHEDULE = "已有排班不会立刻改，重算（会先重排）后才生效"
EXPORT = "只影响导出的四张 HR 表，重新导出即可"
FUTURE = "只影响以后，不用重算"


@dataclass(frozen=True)
class Field:
    key: str          # 对话里用的蛇形名
    dto: str          # AttendanceSettingsDto 的字段
    label: str        # 界面上的名字
    block: str        # 界面上的分块
    kind: str         # int / int? / decimal? / bool / time / group / text / leave_types / pay_types
    effect: str
    unset: str = ""   # 可空项为空时的含义，照界面讲法


FIELDS = (
    Field("period_start_day", "periodStartDay", "周期起始日", "周期与排班", "int", "只影响之后新派生的周期，已有周期不变"),
    Field("schedule_horizon_months", "scheduleHorizonMonths", "排班地平线（月）", "周期与排班", "int", FUTURE),
    Field("schedule_horizon_auto_roll", "scheduleHorizonAutoRoll", "排班地平线自动滚动", "周期与排班", "bool", FUTURE),
    Field("schedule_window_tolerance_hours", "scheduleWindowToleranceHours", "打卡窗口容差（小时）", "周期与排班", "int", RESCHEDULE),
    Field("default_attendance_group", "defaultAttendanceGroupId", "默认考勤组", "周期与排班", "group", RESCHEDULE,
          "不指定（既没有手工分配、也没落进任何规则的在职员工当天没有排班、不核算）"),
    Field("standard_workday_minutes", "standardWorkdayMinutes", "标准工作日（分钟）", "日核算", "int", RECALC),
    Field("half_day_split_time", "halfDaySplitTime", "半天分界时刻", "日核算", "time", RECALC),
    Field("exempt_hire_date", "exemptHireDate", "入职日豁免", "日核算", "bool", RECALC),
    Field("exempt_leave_date", "exemptLeaveDate", "离职日豁免", "日核算", "bool", RECALC),
    Field("half_day_by_work_minutes", "halfDayByWorkMinutes", "半天假勤按班次工时对半", "日核算", "bool", RECALC),
    Field("multi_segment_work_by_outer_punches", "multiSegmentWorkByOuterPunches", "多段班缺中间卡时按首末卡计工时", "日核算", "bool", RECALC),
    Field("segment_work_by_one_punch", "segmentWorkByOnePunch", "有打卡但缺卡的班段照算工时", "日核算", "bool", RECALC),
    Field("deduct_raised_leave_from_work", "deductRaisedLeaveFromWork", "请假多计的分钟从工时里扣", "日核算", "bool", RECALC),
    Field("makeup_acceptance_days", "makeupAcceptanceDays", "上月补卡的核算截止（次月前 N 天内提交才计入）", "申请截止", "int?", RECALC,
          "不设截止，补卡什么时候交都计入"),
    Field("request_acceptance_days", "requestAcceptanceDays", "上月请假、外出、出差的核算截止（次月前 N 天内提交才计入）", "申请截止", "int?", RECALC,
          "不设截止，什么时候交都计入"),
    Field("public_holiday_counts_as_attendance", "publicHolidayCountsAsAttendance", "法定假计入出勤", "应出勤与总出勤", "bool", SUMMARIZE),
    Field("scheduled_days_cover_whole_period", "scheduledDaysCoverWholePeriod", "入离职当月应出勤按整月", "应出勤与总出勤", "bool", SUMMARIZE),
    Field("scheduled_days_follow_group_pattern", "scheduledDaysFollowGroupPattern", "应出勤按考勤组标准规律", "应出勤与总出勤", "bool", SUMMARIZE),
    Field("leave_types_counted_as_attendance", "leaveTypesCountedAsAttendance", "算出勤的假别·月薪与未标记", "算出勤的假别", "leave_types", SUMMARIZE),
    Field("leave_types_counted_as_attendance_general_hourly", "leaveTypesCountedAsAttendanceGeneralHourly", "算出勤的假别·普工计时", "算出勤的假别", "leave_types", SUMMARIZE),
    Field("leave_types_counted_as_attendance_general_hourly_weekday", "leaveTypesCountedAsAttendanceGeneralHourlyWeekday", "算出勤的假别·普工计时·周一至五", "算出勤的假别",
          "leave_types", SUMMARIZE),
    Field("leave_types_counted_as_attendance_hourly", "leaveTypesCountedAsAttendanceHourly", "算出勤的假别·计时", "算出勤的假别", "leave_types", SUMMARIZE),
    Field("leave_types_counted_as_attendance_piece", "leaveTypesCountedAsAttendancePiece", "算出勤的假别·计件", "算出勤的假别", "leave_types", SUMMARIZE),
    Field("saturday_overtime_pay_types", "saturdayOvertimePayTypes", "周六出勤工时记加班的计薪方式", "加班", "pay_types", RECALC),
    Field("hr_report_late_early_penalty_threshold_minutes", "hrReportLateEarlyPenaltyThresholdMinutes", "迟到早退累计折事假·第一档累计超过（分钟）", "导出的四张表", "int?",
          EXPORT, "未启用（不折事假）"),
    Field("hr_report_late_early_penalty_days", "hrReportLateEarlyPenaltyDays", "迟到早退累计折事假·第一档记事假（天）", "导出的四张表", "decimal?", EXPORT, "未启用（不折事假）"),
    Field("hr_report_late_early_penalty_second_threshold_minutes", "hrReportLateEarlyPenaltySecondThresholdMinutes", "迟到早退累计折事假·第二档累计超过（分钟）", "导出的四张表",
          "int?", EXPORT, "未启用（只有一档）"),
    Field("hr_report_late_early_penalty_second_days", "hrReportLateEarlyPenaltySecondDays", "迟到早退累计折事假·第二档记事假（天）", "导出的四张表", "decimal?", EXPORT,
          "未启用（只有一档）"),
    Field("hr_report_makeup_count_includes_missing_cards", "hrReportMakeupCountIncludesMissingCards", "月报的补卡次数含未补的缺卡", "导出的四张表", "bool", EXPORT),
    Field("hr_report_full_attendance_by_weekday_quota", "hrReportFullAttendanceByWeekdayQuota", "一线三张表填全勤", "导出的四张表", "bool", EXPORT),
    Field("holidays_auto_fill", "holidaysAutoFill", "自动填充法定节假日", "节假日与导入", "bool", FUTURE),
    Field("hr_roster_root_department", "hrRosterRootDepartment", "花名册根部门", "节假日与导入", "text", "下次导入花名册时才按新设置建立或挪动部门；改名或清空会在新名字下重建部门树，先问清 HR",
          "不设根，一级部门就是顶层"),
    Field("consecutive_absence_hint_days", "consecutiveAbsenceHintDays", "连续旷工几个工作日就提醒", "页面提醒", "int?", "只改员工逐日页的提醒，不影响核算与导出", "不提醒"),
)
BY_KEY = {f.key: f for f in FIELDS}


def show(field: Field, value, group_name: str | None = None) -> str:
    """一项设置的值写成人话；空值照界面讲法说含义，不写成 0。"""
    from .config_text import hm
    from .labels import label
    if field.kind == "bool":
        return {True: "开", False: "关"}.get(value, "未设")
    if field.kind == "leave_types":
        names = [label("leave_type", v) for v in value or []]
        return "、".join(names) if names else "一个都没选（这类员工请假都算缺勤）"
    if field.kind == "pay_types":
        names = [label("pay_type", v) for v in value or []]
        return "、".join(names) if names else "一个都没选"
    if value is None or value == "":
        return f"未设（{field.unset}）" if field.unset else "未设"
    if field.kind == "group":
        return f"「{group_name}」" if group_name else "已指定一个考勤组，但读不到它的名字"
    if field.kind == "time":
        return hm(value)
    if field.kind == "decimal?":
        return f"{float(value):g}"
    return str(value)
