# 后端枚举既可能按数字也可能按名字序列化，这里两种都认；HR 只看中文
_TABLES: dict[str, dict] = {
    "period_status": {0: "未封账", 1: "已封账", 2: "重开后未封账", "Open": "未封账", "Closed": "已封账", "Reopened": "重开后未封账"},
    "assignment_source": {0: "手工分配", 1: "部门规则", 2: "默认组", 3: "标签规则", 4: "花名册", 5: "企微规则",
                          "Manual": "手工分配", "DepartmentRule": "部门规则", "DefaultGroup": "默认组", "TagRule": "标签规则", "Roster": "花名册", "WeComRule": "企微规则"},
    "change_kind": {0: "新建分配", 1: "改失效日", 2: "关掉分配", 3: "撤销分配",
                    "Create": "新建分配", "UpdateExpiry": "改失效日", "Close": "关掉分配", "Delete": "撤销分配"},
    "change_reason": {0: "新进入规则范围", 1: "换考勤组", 2: "区间变化", 3: "不再是成员", 4: "被排除", 5: "已离职",
                      6: "规则撤销", 7: "被本规则接手", 8: "让位给更高优先级",
                      "Joined": "新进入规则范围", "GroupChanged": "换考勤组", "ExpiryChanged": "区间变化", "NoLongerMember": "不再是成员",
                      "Excluded": "被排除", "Left": "已离职", "RuleDeleted": "规则撤销", "ReplacedByThisRule": "被本规则接手",
                      "YieldedToHigherPriority": "让位给更高优先级"},
    "setup_issue": {0: "无分配", 1: "规则名未知", 2: "分配断档", 3: "缺排班", 4: "排班解析失败", 5: "排班已过期",
                    6: "企微规则与分配不一致", 7: "规则冲突", 8: "离职无日期",
                    9: "花名册考勤组找不到", 10: "不在当月花名册", 11: "有暂存行未处理的账号", 12: "离职后仍有打卡",
                    13: "花名册在职但企微没有", 14: "企微有但对不上花名册", 15: "规则登记为忽略", 16: "离职待确认",
                    "NoAssignment": "无分配", "UnknownRuleName": "规则名未知", "AssignmentGap": "分配断档", "NoSchedule": "缺排班",
                    "ScheduleBlocked": "排班解析失败", "ScheduleStale": "排班已过期", "AssignmentRuleMismatch": "企微规则与分配不一致",
                    "RuleConflict": "规则冲突", "LeftWithoutLeaveDate": "离职无日期",
                    "RosterGroupUnmatched": "花名册考勤组找不到", "NotInRoster": "不在当月花名册",
                    "UnboundAccountSkipped": "有暂存行未处理的账号", "PunchAfterLeave": "离职后仍有打卡",
                    "RosterActiveNotInContacts": "花名册在职但企微没有", "ContactNotOnRoster": "企微有但对不上花名册",
                    "IgnoredRuleName": "规则登记为忽略", "LeaveToConfirm": "离职待确认"},
    "run_status": {0: "排队中", 1: "运行中", 2: "已完成", 3: "完成但有失败", 4: "已放弃",
                   "Queued": "排队中", "Running": "运行中", "Completed": "已完成", "CompletedWithErrors": "完成但有失败", "Abandoned": "已放弃"},
    "pay_type": {0: "月薪", 1: "普工计时", 2: "计时", 3: "计件", "Monthly": "月薪", "GeneralHourly": "普工计时", "Hourly": "计时", "Piece": "计件"},
    "shift_type": {0: "固定班", 1: "弹性班", 2: "自由打卡", "Fixed": "固定班", "Flexible": "弹性班", "Free": "自由打卡"},
    "work_pattern": {0: "周固定", 1: "大小周", 2: "循环", 3: "轮换", "Weekly": "周固定", "AlternatingWeekly": "大小周", "Cycle": "循环", "Rotation": "轮换"},
    "off_schedule_review_reason": {0: "加班", 1: "偶然打卡", 2: "其他", "Overtime": "加班", "Incidental": "偶然打卡", "Other": "其他"},
    "settlement_mode": {0: "系统核算", 1: "人工核算", 2: "全勤推定", "System": "系统核算", "Manual": "人工核算", "PresumedPresent": "全勤推定"},
    # 日历里用补班换来的放假日（CompensatoryRest）与普通周末同叫「休息日」：叫「调休」会被 HR 当成员工请了调休假
    "day_kind": {0: "工作日", 1: "休息日", 2: "法定节假日", 3: "公司假日", 4: "休息日", 5: "调休（算出勤）", "PaidRestDay": "调休（算出勤）",
                "ScheduledWorkday": "工作日", "RestDay": "休息日", "PublicHoliday": "法定节假日", "CompanyHoliday": "公司假日", "CompensatoryRest": "休息日"},
    "day_kind_category": {0: "工作日", 1: "休息日", 2: "法定节假日", "Workday": "工作日", "RestDay": "休息日", "PublicHoliday": "法定节假日"},
    "overtime_compensation": {0: "加班费", 1: "调休", 2: "不计入加班（仅作奖金评定）",
                              "Pay": "加班费", "CompTime": "调休", "NotCounted": "不计入加班（仅作奖金评定）"},
    "schedule_decided_by": {0: "员工排班覆盖", 1: "考勤组排班覆盖", 2: "节假日日历", 3: "考勤组排班规律",
                            4: "按打卡匹配", 5: "按假勤单据", 6: "无卡，按默认班次", 7: "无上班卡，按默认班次",
                            "EmployeeOverride": "员工排班覆盖", "GroupOverride": "考勤组排班覆盖", "HolidayCalendar": "节假日日历",
                            "Pattern": "考勤组排班规律", "MatchedByPunch": "按打卡匹配", "MatchedByRequest": "按假勤单据",
                            "MatchPending": "无卡，按默认班次", "MatchedByDefault": "无上班卡，按默认班次"},
    "override_kind": {0: "上班", 1: "休息", 2: "调休（算出勤）", "ScheduledWorkday": "上班", "RestDay": "休息", "PaidRestDay": "调休（算出勤）"},
    "calculated_reason": {0: "已核算", 1: "未到核算时点", 2: "周期已封账", 3: "核算失败", 4: "未核算", 5: "打卡数据未导入到这天",
                          "Calculated": "已核算", "NotEnded": "未到核算时点", "Closed": "周期已封账", "Failed": "核算失败",
                          "NotCalculated": "未核算", "NoPunchData": "打卡数据未导入到这天"},
    "calc_warning": {"NoShift": "工作日未指定班次", "UnusedPunches": "有打卡未归入任何段", "RequestOutsideShift": "申请时段与班次无交集",
                     "PolicyMissing": "缺少假期口径配置", "GroupMissing": "考勤组不存在，迟到早退未折算旷工", "RequestOverlap": "同类申请时段重叠，重叠部分只计一次",
                     "RequestKindOverlap": "外出与出差时段重叠，重叠部分按出差计",
                     "MakeupExpired": "补卡晚于核算截止，未计入", "CalibrationSuperseded": "打卡被企微管理员校准取代，未计入", "MakeupNotApproved": "补卡未通过，同分钟的打卡未计入",
                     "OvertimeMakeup": "补卡记为加班打卡，所在组没开统计加班，未计入",
                     "OvertimeStartMissing": "班次没配加班起算时刻，加班未统计", "RaisedLeaveDeducted": "请假多计的分钟已从工时扣除", "OvertimeTemplateMissing": "非工作日取不到可套用的固定班次，加班未统计",
                     "OvertimeUnpaired": "非工作日的打卡配不成对，加班未统计", "RequestExpired": "假勤申请晚于核算截止，未计入",
                     "MakeupSideMismatch": "补卡类型与时刻不符，按时刻归入上下班",
                     "ReversedPunchUnpaired": "有张卡企微记的上 / 下班与它的时刻对不上（如下班时记成了上班），已按时刻算作上下班；结果不对请人工纠正"},
    "leave_type": {0: "病假", 1: "年假", 2: "事假", 3: "产假", 4: "陪产假", 5: "丧假", 6: "婚假", 7: "工伤假", 8: "调休假", 9: "公司年假", 99: "其他",
                  "Sick": "病假", "Annual": "年假", "Personal": "事假", "Maternity": "产假", "Paternity": "陪产假", "Bereavement": "丧假",
                  "Marriage": "婚假", "WorkInjury": "工伤假", "CompensatoryTime": "调休假", "CompanyAnnual": "公司年假", "Other": "其他"},
    "request_kind": {0: "请假", 1: "外出", 2: "出差", "Leave": "请假", "Outing": "外出", "BusinessTrip": "出差"},
    "request_status": {0: "已通过", 1: "已撤销", 2: "审批中", 3: "已驳回", "Approved": "已通过", "Revoked": "已撤销", "Pending": "审批中", "Rejected": "已驳回"},
    "punch_source": {0: "企微", 1: "补卡生成", 2: "HR 补录", "WeCom": "企微", "Makeup": "补卡生成", "Manual": "HR 补录"},
    "punch_kind": {0: "上下班卡", 1: "外出卡", "Normal": "上下班卡", "Outing": "外出卡"},
    "wecom_mark": {0: "", 1: "失效", 2: "管理员校准", "None": "", "Invalid": "失效", "Calibrated": "管理员校准"},
    "issue_status": {0: "可补", 1: "已过期", "Open": "可补", "Expired": "已过期"},
    "employee_status": {0: "在职", 1: "离职", "Active": "在职", "Left": "离职"},
    "correction_kind": {0: "补打卡", 1: "作废打卡", 2: "补假勤单", 3: "豁免当天判定", 4: "确认无误", 5: "确认排班", 6: "假勤对比", 7: "以文员表为准", 8: "以系统为准",
                        "AddPunch": "补打卡", "VoidPunch": "作废打卡", "AddRequest": "补假勤单", "ExcuseDay": "豁免当天判定", "Confirm": "确认无误", "ConfirmSchedule": "确认排班", "LeaveDuration": "假勤对比",
                        "ClerkDay": "以文员表为准", "KeepSystem": "以系统为准"},
    "correction_status": {0: "有效", 1: "已撤销", "Active": "有效", "Revoked": "已撤销"},
    "review_kind": {0: "未复核", 1: "已纠正", 2: "确认无误", "None": "未复核", "Corrected": "已纠正", "Confirmed": "确认无误"},
    "confirm_skip_reason": {0: "没有异常", 1: "已纠正", 2: "已确认", 3: "不在周期内", 4: "班次与打卡不符，要逐天确认",
                            "NoIssue": "没有异常", "Corrected": "已纠正", "Confirmed": "已确认", "OutsidePeriod": "不在周期内",
                            "ShiftMismatch": "班次与打卡不符，要逐天确认"},
    "bulk_makeup_skip_reason": {0: "这一天已不需要补卡", 1: "已有这张卡", 2: "这张卡已不缺", 3: "这一分钟已有卡",
                                "DayNotListed": "这一天已不需要补卡", "AlreadyPunched": "已有这张卡", "NoLongerMissing": "这张卡已不缺", "SameMinute": "这一分钟已有卡"},
    "revoke_confirm_skip_reason": {0: "没有确认", 1: "不在周期内", "NotConfirmed": "没有确认", "OutsidePeriod": "不在周期内"},
    "day_part": {0: "上午", 1: "下午", "Morning": "上午", "Afternoon": "下午"},
    "granularity": {0: "按时刻", 1: "按半天", "Hourly": "按时刻", "HalfDay": "按半天"},
    "duration_unit": {0: "小时", 1: "天", "Hours": "小时", "Days": "天"},
    "holiday_entry_type": {0: "法定节假日", 1: "公司假日", 2: "调休上班", 3: "补休",
                           "Public": "法定节假日", "Company": "公司假日", "WorkdayCompensation": "调休上班", "RestCompensation": "补休"},
    "holiday_entry_source": {0: "手工", 1: "法定", "Manual": "手工", "Statutory": "法定"},
    "unbound_reason": {0: "花名册无此姓名", 1: "花名册重名", 2: "同一账号多个姓名", 3: "同名员工已绑定其他账号", 4: "导出里没有姓名",
                       5: "HR 解绑过，需手动绑定",
                       "NotInRoster": "花名册无此姓名", "DuplicateNameInRoster": "花名册重名", "MultipleNamesForAccount": "同一账号多个姓名",
                       "EmployeeBoundToOtherAccount": "同名员工已绑定其他账号", "NoName": "导出里没有姓名",
                       "UnboundByHr": "HR 解绑过，需手动绑定"},
    "unbound_status": {0: "待处理", 1: "已忽略", 2: "已绑定", "Pending": "待处理", "Ignored": "已忽略", "Bound": "已绑定"},
    "binding_source": {0: "沿用", 1: "按姓名自动绑定", 2: "手工绑定", "Legacy": "沿用", "AutoByName": "按姓名自动绑定", "Manual": "手工绑定"},
    "import_row_outcome": {0: "失败", 1: "撤销", 2: "提醒", 3: "跳过", "Failed": "失败", "Revoked": "撤销", "Warning": "提醒", "Skipped": "跳过"},
    "import_kind": {0: "打卡", 1: "请假", 2: "外出", 3: "出差", 4: "补卡", 5: "企微花名册", 6: "排班", 7: "离职记录", 8: "企微标签", 9: "HR 花名册", 10: "加班申请", 11: "一线文员表", 12: "弹性时长打卡",
                    "Punch": "打卡", "Leave": "请假", "Outing": "外出", "BusinessTrip": "出差", "Makeup": "补卡", "Roster": "企微花名册",
                    "Schedule": "排班", "Termination": "离职记录", "Tag": "企微标签", "HrRoster": "HR 花名册", "Overtime": "加班申请", "FrontlineSheet": "一线文员表", "OvertimeMachine": "弹性时长打卡"},
    "bulk_status": {0: "预览中", 1: "待确认", 2: "导入中", 3: "等待后台作业", 4: "核算中", 5: "已完成", 6: "已停止", 7: "已放弃",
                    "Previewing": "预览中", "AwaitingConfirmation": "待确认", "Importing": "导入中", "WaitingForJobs": "等待后台作业",
                    "Recalculating": "核算中", "Completed": "已完成", "Stopped": "已停止", "Discarded": "已放弃"},
    "file_recognition": {0: "无法读取", 1: "重复文件", 2: "已识别", 3: "已停用的种类", 4: "疑似但不完整", 5: "无法识别",
                         "Unreadable": "无法读取", "Duplicate": "重复文件", "Recognized": "已识别", "RetiredKind": "已停用的种类",
                         "Incomplete": "疑似但不完整", "Unrecognized": "无法识别"},
    "bulk_item_outcome": {0: "未执行", 1: "已导入", 2: "整份失败", 3: "因停止未执行", 4: "已移出",
                          "Pending": "未执行", "Imported": "已导入", "Failed": "整份失败", "NotRunStopped": "因停止未执行", "Excluded": "已移出"},
    "bulk_period_skip": {1: "跳过：已封账", 2: "跳过：尚未开始", 3: "因文件失败未核算", 4: "未勾选，有本批数据但不重算", 5: "未能发起",
                         "Closed": "跳过：已封账", "NotStarted": "跳过：尚未开始", "FileFailed": "因文件失败未核算",
                         "NotSelected": "未勾选，有本批数据但不重算", "StartFailed": "未能发起"},
    "bulk_blocker": {0: "没有可导入的文件", 1: "HR 花名册多于一份，请移出多余的", 2: "本批有 HR 花名册，请选择所属月份",
                     3: "HR 花名册试运行失败，请检查文件", 4: "还没有导入过 HR 花名册，本批也没有，请先加入花名册",
                     "NothingToImport": "没有可导入的文件", "MultipleRosters": "HR 花名册多于一份，请移出多余的",
                     "MonthMissing": "本批有 HR 花名册，请选择所属月份", "RosterPreviewFailed": "HR 花名册试运行失败，请检查文件",
                     "RosterNeverImported": "还没有导入过 HR 花名册，本批也没有，请先加入花名册"},
    "close_blocker": {0: "已封账", 1: "周期还没结束", 2: "有重算正在跑", 3: "有排班还在排队重排",
                      "AlreadyClosed": "已封账", "NotEnded": "周期还没结束", "RecalculationRunning": "有重算正在跑", "RegenerationPending": "有排班还在排队重排"},
    "bulk_issue": {0: "解析失败", 1: "请假类型未映射", "ParseError": "解析失败", "UnmappedLeaveType": "请假类型未映射"},
    "rounding_mode": {0: "向上", 1: "四舍五入", 2: "向下", "Up": "向上", "Nearest": "四舍五入", "Down": "向下"},
    "request_adjustment_reason": {0: "取整", 1: "起步", 2: "起步受限", 3: "未配置口径", 4: "推不出原因", 5: "相连合算", 6: "时刻零碎", 7: "按天计", 8: "HR 选企微时长", 9: "班外照单据计入",
                                  "Rounding": "取整", "Minimum": "起步", "MinimumLimited": "起步受限", "Unconfigured": "未配置口径", "Unexplained": "推不出原因",
                                  "ContiguousMinimum": "相连合算", "FragmentedTime": "时刻零碎", "HalfDay": "按天计", "StatedChosen": "HR 选企微时长", "OutsideShift": "班外照单据计入"},
    "policy_unit": {0: "按小时", 1: "按天", "Hours": "按小时", "Days": "按天"},
    "adjusted_category": {0: "折算", 1: "时刻零碎", "Adjusted": "折算", "Fragmented": "时刻零碎"},
    "leave_duration_basis": {0: "按排班工作日", 1: "按自然日", "ScheduledWorkdays": "按排班工作日", "CalendarDays": "按自然日"},
}


# 已废弃的旧叫法：仍能解析，但输出一律用表里的名字
_ALIASES: dict[str, dict[str, int]] = {"settlement_mode": {"自动核算": 0}}


def label(kind: str, value) -> str:
    return _TABLES[kind].get(value, str(value))


def reverse(kind: str, zh: str) -> int:
    """中文名倒查回后端枚举的整数值；找不到抛 KeyError，由调用方转成对 HR 友好的话。
    只从表里查整数键，不查英文枚举名——避免把英文名当成合法输入。"""
    if zh in _ALIASES.get(kind, {}):
        return _ALIASES[kind][zh]
    for value, name in _TABLES[kind].items():
        if isinstance(value, int) and name == zh:
            return value
    raise KeyError(zh)


def options(kind: str) -> list[str]:
    """列出这个枚举全部的中文选项，供校验失败时的提示用；和 label()/reverse() 共用同一份表，不会跟着漂移。"""
    return [name for value, name in _TABLES[kind].items() if isinstance(value, int)]
# 同一件事的另一个名字：几处 change_kind 用它把 HR 的中文换回后端整数
parse_label = reverse
