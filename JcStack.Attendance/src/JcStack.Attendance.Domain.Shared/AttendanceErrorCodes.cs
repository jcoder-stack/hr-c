namespace JcStack.Attendance;

public static class AttendanceErrorCodes
{
    // Policy 0101xx
    public const string ShiftSegmentsInvalid = "Attendance:010101";
    public const string ShiftCodeAlreadyExists = "Attendance:010102";
    public const string ShiftFlexibleConfigInvalid = "Attendance:010103";
    public const string ShiftRestPeriodInvalid = "Attendance:010104";
    public const string ShiftPunchWindowInvalid = "Attendance:010105";
    public const string ShiftInUse = "Attendance:010106";
    public const string HolidayCalendarNotFound = "Attendance:010111";
    public const string HolidayEntryDateOutOfYear = "Attendance:010112";
    public const string HolidayCalendarCodeYearAlreadyExists = "Attendance:010113";
    public const string HolidayCalendarInactive = "Attendance:010114";
    public const string HolidayCalendarInUse = "Attendance:010115";
    public const string HolidayCalendarDefaultInUse = "Attendance:010116";
    public const string WorkPatternInvalid = "Attendance:010121";
    public const string AttendanceGroupCodeAlreadyExists = "Attendance:010122";
    public const string OvertimeRulesIncomplete = "Attendance:010123";
    public const string ShiftNotFound = "Attendance:010124";
    public const string ShiftTypeImmutable = "Attendance:010125";
    public const string AttendanceGroupInUse = "Attendance:010126";
    public const string AttendanceGroupInactive = "Attendance:010127";
    /// <summary>删除考勤组时仍有引用；口径比停用严，未封账周期里的历史引用也算。</summary>
    public const string AttendanceGroupDeleteInUse = "Attendance:010129";
    public const string ShiftMatchInvalid = "Attendance:010130";
    public const string OvertimeStartTimeMissing = "Attendance:010131";
    /// <summary>同一个规则名（完整名称或去括号键）同一天只能有一条有效对应。</summary>
    public const string RuleMappingOverlap = "Attendance:010132";
    public const string RuleMappingPeriodInvalid = "Attendance:010133";
    /// <summary>修正、新增或删除的规则版本覆盖的日子里有已封账的。</summary>
    public const string PolicyVersionClosed = "Attendance:010134";
    /// <summary>考勤组或班次至少要留一版规则。</summary>
    public const string PolicyVersionLast = "Attendance:010135";
    public const string WeComRuleAssignmentReadOnly = "Attendance:010136";
    /// <summary>考勤组或班次已有多版规则（或唯一一版带生效日），修改、读取、删除都要指明哪一版的生效日。</summary>
    public const string PolicyVersionDateRequired = "Attendance:010137";
    /// <summary>与 <see cref="RuleMappingOverlap"/> 同义，撞上的那条登记一直有效、没有失效日。</summary>
    public const string RuleMappingOverlapOpenEnded = "Attendance:010138";

    // Schedule 0102xx
    public const string AssignmentPeriodInvalid = "Attendance:010201";
    public const string AssignmentOverlap = "Attendance:010202";
    public const string ScheduleOverrideShiftRequired = "Attendance:010203";
    public const string ScheduleRangeTooLarge = "Attendance:010204";
    public const string RosterRangeTooLarge = "Attendance:010205";
    public const string RosterTargetRequired = "Attendance:010206";
    public const string AssignmentAnchorNotMonday = "Attendance:010207";
    public const string AssignmentAnchorNotApplicable = "Attendance:010208";
    /// <summary>分配规则的人群必须恰好来自部门或标签之一。</summary>
    public const string AssignmentRuleTargetInvalid = "Attendance:010212";
    /// <summary>逐日解析抛出的异常不是已知的配置错误（如非 BusinessException，或 BusinessException 未带错误码）时的兜底码，用于巡检探针。</summary>
    public const string ScheduleConfigurationUnresolvable = "Attendance:010209";
    /// <summary>该日已有排班行，但按当前配置重新解析出的结果与它不同——重排会改写它，用于巡检探针。</summary>
    public const string ScheduleStale = "Attendance:010210";
    public const string SchedulePunchWindowClipped = "Attendance:010211";
    /// <summary>核对结论选「其他」时必须写备注。</summary>
    public const string OffScheduleReviewNoteRequired = "Attendance:010213";
    /// <summary>调班的上班日与休息日不能是同一天。</summary>
    public const string ScheduleSwapSameDay = "Attendance:010214";
    /// <summary>调班的两天要一天原本上班、一天原本不上班。</summary>
    public const string ScheduleSwapNotOpposite = "Attendance:010215";
    /// <summary>调班的某一天这个人不在职：那天的排班不会生成，写进去只剩一半。</summary>
    public const string ScheduleSwapNotEmployed = "Attendance:010216";

    // Directory 0103xx
    public const string EmployeeExternalIdAlreadyExists = "Attendance:010301";
    public const string EmployeeNoAlreadyExists = "Attendance:010302";
    public const string DepartmentParentCycle = "Attendance:010303";
    public const string EmployeeDatesInvalid = "Attendance:010304";
    public const string DepartmentInUse = "Attendance:010305";
    public const string EmployeeTagNameAlreadyExists = "Attendance:010306";
    /// <summary>企微同步来的标签不接受手工改动，整条只读。</summary>
    public const string EmployeeTagNotEditable = "Attendance:010307";
    public const string EmployeeTagMemberAlreadyExists = "Attendance:010308";
    public const string EmployeeTagMemberNotDepartment = "Attendance:010309";
    public const string EmployeeTagInUse = "Attendance:010310";
    public const string EmployeeNotLeft = "Attendance:010311";
    public const string EmployeeRehireDateNotAfterLeave = "Attendance:010312";
    public const string EmployeeTagInactive = "Attendance:010313";
    public const string UnboundAccountAlreadyIgnored = "Attendance:010314";
    public const string UnboundAccountAlreadyBound = "Attendance:010315";
    public const string EmployeeAlreadyBound = "Attendance:010316";
    public const string EmployeeHasNoWeComAccount = "Attendance:010317";
    public const string EmployeeNameDuplicate = "Attendance:010318";
    public const string EmploymentSpansOverlap = "Attendance:010319";
    public const string EmploymentNotEnded = "Attendance:010320";

    // Import 0104xx
    public const string ImportFileFormatInvalid = "Attendance:010401";
    public const string ImportBatchNotRollbackable = "Attendance:010402";
    public const string ImportFileTooLarge = "Attendance:010403";
    public const string ImportKindUnsupported = "Attendance:010404";
    public const string LeaveTypeMapInvalid = "Attendance:010405";
    public const string ImportBatchSuperseded = "Attendance:010406";
    public const string ImportBatchRollbackNotSupported = "Attendance:010407";
    public const string ImportMonthRequired = "Attendance:010408";
    public const string ImportHrRosterMissing = "Attendance:010409";
    public const string ImportTooManySheets = "Attendance:010410";
    public const string ImportTooManyRows = "Attendance:010411";
    public const string BulkImportRunning = "Attendance:010412";
    public const string BulkImportAlreadyActive = "Attendance:010413";
    public const string BulkImportInvalidState = "Attendance:010414";
    public const string BulkImportBlocked = "Attendance:010415";
    public const string BulkImportTooLarge = "Attendance:010416";
    public const string BulkImportNoFiles = "Attendance:010417";
    public const string BulkImportWaitTimeout = "Attendance:010418";
    public const string HrRosterOpenRowsShareName = "Attendance:010419";
    public const string HrRosterNameMatchesSeveralEmployees = "Attendance:010420";
    public const string BulkImportInvalidPeriod = "Attendance:010421";

    /// <summary>接口同步产生的批次不能回滚，下一次同步会重新拉取。</summary>
    public const string ImportBatchFromSync = "Attendance:010423";

    // Calculation 0105xx
    public const string RecalculationRangeTooLarge = "Attendance:010501";
    public const string RecalculationAlreadyRunning = "Attendance:010502";
    public const string RequestPolicyAlreadyExists = "Attendance:010503";
    public const string RequestPolicyInvalid = "Attendance:010504";
    public const string AbsenceThresholdInvalid = "Attendance:010505";
    public const string IssueQueryRangeTooLarge = "Attendance:010506";

    // Settlement 0106xx
    public const string PeriodNotFound = "Attendance:010601";
    public const string PeriodClosed = "Attendance:010602";
    public const string PeriodAlreadyClosed = "Attendance:010603";
    public const string PeriodNotClosed = "Attendance:010604";
    public const string PeriodNotEnded = "Attendance:010605";
    public const string PeriodReasonRequired = "Attendance:010606";
    public const string RecalculationRunNotActive = "Attendance:010607";
    public const string PeriodRecalculationRunning = "Attendance:010608";
    public const string ShiftFreeConfigInvalid = "Attendance:010609";
    public const string PeriodRegenerationPending = "Attendance:010610";
    /// <summary>巡检给「无分配」行的原因码：该员工不匹配任何分配规则，也没有手工分配。</summary>
    public const string SetupNoAssignment = "Attendance:010611";
    /// <summary>巡检给「离职无日期」行的原因码：状态为离职却没有离职日期。</summary>
    public const string SetupLeftWithoutLeaveDate = "Attendance:010612";
    public const string SettlementBusy = "Attendance:010613";
    public const string WeComReportInvalid = "Attendance:010614";
    public const string WeComReconcileNotSummarized = "Attendance:010615";
    public const string FrontlineSheetInvalid = "Attendance:010616";
    /// <summary>这一格不能以文员表为准（司龄假、公假、法定节假日、空格等没有能直接记的数字）。</summary>
    public const string FrontlineCannotUseClerk = "Attendance:010617";
    /// <summary>格子本身能套用，但系统这一天不行（没有排班行、休息日只写了符号、取不到本组班次、HR 已单独排过）。</summary>
    public const string FrontlineClerkDayUnavailable = "Attendance:010618";
    /// <summary>「算出勤的假别」设置里写了不认识的假别名称。</summary>
    public const string AttendanceCreditLeaveTypeInvalid = "Attendance:010619";
    /// <summary>巡检给「规则登记为忽略」行的原因码：企微所属规则在规则对应表里登记为忽略。</summary>
    public const string SetupIgnoredRuleName = "Attendance:010620";
    /// <summary>周期经过的月份缺花名册，不能封账；Months 为缺的月份。</summary>
    public const string PeriodRosterMissing = "Attendance:010621";
    public const string DepartmentSheetNameInvalid = "Attendance:010622";
    public const string DepartmentSheetNameDuplicate = "Attendance:010623";
    /// <summary>本周期没有在用的文员表，部门考勤表没有可照的结构。</summary>
    public const string DepartmentSheetNoClerkSheets = "Attendance:010624";

    // Sync 0108xx
    public const string SyncAlreadyRunning = "Attendance:010802";
    public const string WeComNotConfigured = "Attendance:010805";
    /// <summary>企微请求失败；Detail 只含接口名、errcode 与截断的 errmsg。</summary>
    public const string WeComRequestFailed = "Attendance:010806";
    /// <summary>审批单字段设置无效；Detail 为具体原因。</summary>
    public const string WeComApprovalFieldsInvalid = "Attendance:010807";
    /// <summary>企微查不到这个账号，可能没绑定、已被删除或不在应用可见范围。</summary>
    public const string WeComAccountNotInDirectory = "Attendance:010820";
    public const string EmployeeSyncRangeOutside = "Attendance:010821";
    /// <summary>整期同步被前置条件挡住；Reason 为具体原因。</summary>
    public const string PeriodSyncBlocked = "Attendance:010830";

    // Correction 0111xx
    public const string CorrectionPeriodClosed = "Attendance:011101";
    public const string CorrectionReasonTooShort = "Attendance:011102";
    public const string CorrectionAlreadyRevoked = "Attendance:011103";
    public const string CorrectionTargetPunchNotFound = "Attendance:011104";
    public const string CorrectionAttachmentInvalid = "Attendance:011105";
    public const string CorrectionPayloadInvalid = "Attendance:011106";
    public const string CorrectionNothingToConfirm = "Attendance:011107";
    public const string CorrectionNothingToRevoke = "Attendance:011108";
    public const string LeaveComparisonNotEligible = "Attendance:011109";

    // Overtime review 0112xx
    public const string OvertimeDecisionWithoutRequest = "Attendance:011201";
    public const string OvertimeManualMinutesInvalid = "Attendance:011202";
    public const string OvertimeDecisionWithoutClerk = "Attendance:011203";

    // Overtime machine 0113xx
    public const string OvertimeMachineSheetInvalid = "Attendance:011301";
    public const string OvertimeMachineRuleTimesInvalid = "Attendance:011302";
    public const string OvertimeMachineRangeInvalid = "Attendance:011303";
    public const string OvertimeMachineRuleIncomplete = "Attendance:011304";
    public const string OvertimeMachineRuleMinLastPunchInvalid = "Attendance:011305";
    public const string OvertimeMachineTargetInvalid = "Attendance:011306";
    public const string OvertimeMachineRuleLunchInvalid = "Attendance:011307";

    // Bulk makeup 0114xx
    public const string BulkMakeupSheetInvalid = "Attendance:011401";
    public const string BulkMakeupHasErrors = "Attendance:011402";

    // Bulk excuse 0115xx
    public const string BulkExcuseSheetInvalid = "Attendance:011501";
    public const string BulkExcuseHasErrors = "Attendance:011502";

    // McpKeys 0107xx
    public const string McpKeyNameAlreadyExists = "Attendance:010701";
    public const string McpKeyLimitReached = "Attendance:010702";
    public const string McpKeyExpiryInPast = "Attendance:010703";
    public const string McpKeyUsableCannotBeDeleted = "Attendance:010704";
}
