from dataclasses import dataclass


@dataclass(frozen=True)
class Endpoint:
    method: str
    path: str
    query: tuple[str, ...]
    response: tuple[str, ...]


# ExpansionPlanDto：assignment-rules / employee-tags 的各种 preview 端点共用同一个响应形状
# （hrc_mcp/changes/render.py::render_expansion 统一读取）。
_EXPANSION_FIELDS: tuple[str, ...] = (
    "created", "updated", "closed", "overriddenMoreSpecificRules", "newConflictEmployees",
    "changes[].employeeId", "changes[].employeeName", "changes[].employeeNo", "changes[].weComAccount", "changes[].departmentName",
    "changes[].kind", "changes[].fromGroupName", "changes[].toGroupName", "changes[].from", "changes[].to", "changes[].reason",
    "changes[].shadowedBy", "changes[].shadowedDays", "changes[].shadowedFully",
    "conflicts[].employeeId", "conflicts[].employeeName", "conflicts[].employeeNo", "conflicts[].weComAccount",
    "conflicts[].rules[].ruleId", "conflicts[].rules[].targetName", "conflicts[].rules[].attendanceGroupName",
    "conflicts[].rules[].priority", "conflicts[].rules[].isTarget",
)

# ConfigChangeImpactDto：考勤组 / 班次的 update/preview 共用（render.py::render_config_impact）。
_CONFIG_IMPACT_FIELDS: tuple[str, ...] = ("changedFields", "days", "employees", "from", "to")

# CorrectionPreviewDto：新建纠正预览与作废纠正预览共用同一个响应形状（render.py::render_correction_preview）。
_CORRECTION_PREVIEW_FIELDS: tuple[str, ...] = (
    "days[].date", "days[].before.issueFlags", "days[].before.absentMinutes", "days[].before.lateMinutes", "days[].before.earlyLeaveMinutes",
    "days[].before.leaveMinutes", "days[].before.outingMinutes", "days[].before.businessTripMinutes", "days[].before.totalWorkMinutes",
    "days[].before.punchCount",
    "days[].after.issueFlags", "days[].after.absentMinutes", "days[].after.lateMinutes", "days[].after.earlyLeaveMinutes",
    "days[].after.leaveMinutes", "days[].after.outingMinutes", "days[].after.businessTripMinutes", "days[].after.totalWorkMinutes",
    "days[].after.punchCount",
    "days[].changed", "suggestedDuration", "suggestedUnit", "totalAppliedMinutes", "reviewOnly",
)

# BatchAssignmentPlanDto：assignments/batch/preview 的响应（render.py::render_batch）。
_BATCH_ROW_FIELDS = ("employeeId", "employeeName", "employeeNo", "weComAccount", "departmentName", "attendanceGroupName", "ruleId", "effectiveDate", "expiryDate")
_BATCH_KEYS = ("create", "truncateManual", "deleteManual", "postponeManual", "splitManual", "overrideRule", "rejected")
_BATCH_FIELDS: tuple[str, ...] = tuple(f"{k}[].{f}" for k in _BATCH_KEYS for f in _BATCH_ROW_FIELDS) + ("overrideRuleEmployeeCount",)


# BulkImportTaskDto：批量导入任务详情（hrc_mcp/bulk.py 统一读取）。
_BULK_BATCH = ("created", "updated", "revoked", "skipped", "failed", "failureMessage", "rows[].message")
_BULK_TASK_FIELDS: tuple[str, ...] = (
    "id", "status", "month", "recalculatePeriods", "fileCount", "creatorId", "creationTime", "stopReason", "waitTimedOut", "blockers",
    "files[].fileName", "files[].recognition", "files[].message",
    "files[].items[].id", "files[].items[].kind", "files[].items[].sheet", "files[].items[].warning", "files[].items[].executionOrder",
    "files[].items[].excluded", "files[].items[].previewFailure", "files[].items[].totalRows", "files[].items[].dataFrom",
    "files[].items[].dataTo", "files[].items[].parseErrorCount", "files[].items[].dominantMonth", "files[].items[].rosterPreviewFailure",
    "files[].items[].outcome", "files[].items[].failureMessage",
    "files[].items[].issues[].kind", "files[].items[].issues[].rowNo", "files[].items[].issues[].account",
    "files[].items[].issues[].message", "files[].items[].issues[].count",
    *(f"files[].items[].previewBatch.{f}" for f in _BULK_BATCH),
    *(f"files[].items[].batch.{f}" for f in _BULK_BATCH),
    "periods[].periodCode", "periods[].runId", "periods[].runStatus", "periods[].skip", "periods[].errorCode",
    "estimatedPeriods[].periodCode", "estimatedPeriods[].skip",
    "pendingAccountCount", "pendingRowCount",
)

# 四种单据列表共用的查询参数与响应公共字段（hrc_mcp 按 kind 拼路径读取）。
_REQUEST_QUERY: tuple[str, ...] = ("EmployeeId", "From", "To", "Status", "MaxResultCount", "SkipCount")
_REQUEST_COMMON: tuple[str, ...] = ("totalCount", "items[].employeeId", "items[].employeeName", "items[].status", "items[].reason", "items[].approvalComment",
                                    "items[].correctionId")

# MCP server 读写后端的全部契约面。Python 没有编译期检查，这份清单就是它的替代：字段没了，脚本先红，不会以「对 HR 讲错话」的形式浮现。
ENDPOINTS: tuple[Endpoint, ...] = (
    Endpoint("GET", "/api/attendance/employees", ("Filter", "Status", "MaxResultCount", "SkipCount"),
             ("totalCount", "items[].id", "items[].name", "items[].status", "items[].employments[].hireDate", "items[].employments[].leaveDate",
              "items[].externalIds[].provider", "items[].externalIds[].value",
              "items[].externalIds[].bindingSource", "items[].externalIds[].matchedName", "items[].externalIds[].boundAt",
              "items[].departments[].departmentId", "items[].departments[].path")),
    Endpoint("GET", "/api/attendance/wecom-accounts", ("Status", "Filter", "SkipCount", "MaxResultCount"),
             ("totalCount", "items[].account", "items[].seenNames", "items[].firstSeen", "items[].lastSeen", "items[].reason", "items[].status",
              "items[].pendingRowCount", "items[].boundEmployeeId", "items[].boundEmployeeName",
              "items[].batches[].batchId", "items[].batches[].fileName", "items[].batches[].kind", "items[].batches[].rowCount")),
    Endpoint("GET", "/api/attendance/wecom-accounts/{account}/bind-preview", ("employeeId",),
             ("employeeName", "archiveNo", "employeeCurrentAccount", "rowsByKind", "dataFrom", "dataTo", "closedRows")),
    Endpoint("POST", "/api/attendance/wecom-accounts/{account}/bind", (),
             ("created", "updated", "skippedClosed", "skippedOther", "batchIds")),
    Endpoint("POST", "/api/attendance/wecom-accounts/{account}/ignore", (), ()),
    Endpoint("POST", "/api/attendance/wecom-accounts/by-employee/{employeeId}/unbind", (), ("account", "affectedBatchIds")),
    Endpoint("GET", "/api/attendance/imports", ("MaxResultCount",), ("items[].id", "items[].fileName", "items[].kind", "items[].creationTime")),
    Endpoint("GET", "/api/attendance/imports/{id}", (), ("id", "failed", "rows[].rowNo", "rows[].outcome", "rows[].message", "rows[].employeeExternalId")),
    Endpoint("GET", "/api/attendance/employee-tags/by-employees", ("EmployeeIds",),
             ("items[].employeeId", "items[].tags[].tagId", "items[].tags[].name", "items[].tags[].named")),
    Endpoint("GET", "/api/attendance/schedules", ("EmployeeId", "From", "To"),
             ("items[].date", "items[].attendanceGroupId", "items[].assignmentSource", "items[].decidedBy")),
    Endpoint("GET", "/api/attendance/schedule-overrides", ("Scope", "TargetId", "From", "To", "MaxResultCount"),
             ("items[].id", "items[].correctionId")),
    Endpoint("GET", "/api/attendance/schedules/groups/{attendanceGroupId}", ("From", "To"),
             ("items[].employeeId", "items[].date", "items[].kind", "items[].shiftId", "items[].attendanceGroupId", "items[].decidedBy")),
    Endpoint("GET", "/api/attendance/schedules/roster", ("EmployeeIds", "From", "To"),
             ("employees[].id", "employees[].name", "employees[].employeeNo", "employees[].departmentName",
              "days[].employeeId", "days[].date", "days[].kind", "days[].shiftId", "days[].attendanceGroupId")),
    Endpoint("GET", "/api/attendance/leave-requests", _REQUEST_QUERY,
             (*_REQUEST_COMMON, "items[].leaveType", "items[].dateFrom", "items[].dateTo", "items[].startPart", "items[].endPart",
              "items[].resolvedStartLocal", "items[].resolvedEndLocal", "items[].startUtc", "items[].endUtc", "items[].statedText")),
    Endpoint("GET", "/api/attendance/outing-requests", _REQUEST_QUERY,
             (*_REQUEST_COMMON, "items[].dateFrom", "items[].dateTo", "items[].startUtc", "items[].endUtc", "items[].statedText", "items[].location")),
    Endpoint("GET", "/api/attendance/business-trip-requests", _REQUEST_QUERY,
             (*_REQUEST_COMMON, "items[].dateFrom", "items[].dateTo", "items[].startPart", "items[].endPart",
              "items[].resolvedStartLocal", "items[].resolvedEndLocal", "items[].statedText", "items[].destination")),
    Endpoint("GET", "/api/attendance/makeup-requests", _REQUEST_QUERY,
             (*_REQUEST_COMMON, "items[].date", "items[].slotText", "items[].punchTimeUtc")),
    Endpoint("GET", "/api/attendance/schedules/resolve", ("employeeId", "date"),
             ("attendanceGroupId", "assignmentSource", "kind")),
    Endpoint("GET", "/api/attendance/attendance-groups/{id}", (),
             ("name", "isActive", "code", "workPattern", "holidayCalendarCode", "monthlyOvertimeCapMinutes", "makeupDeadlineHours",
              "generateIssues", "settlementMode", "lateAbsenceGraceMinutes", "lateAbsenceStepMinutes",
              "earlyLeaveAbsenceGraceMinutes", "earlyLeaveAbsenceStepMinutes", "overtimeEnabled", "overtimeRules", "shiftMatch", "rulesEffectiveFrom",
              "versions[].effectiveFrom", "versions[].name")),
    Endpoint("GET", "/api/attendance/attendance-groups/{id}/version", ("date",),
             ("name", "workPattern", "shiftMatch", "overtimeRules", "rulesEffectiveFrom", "versions[].effectiveFrom")),
    Endpoint("GET", "/api/attendance/shifts/{id}/version", ("date",),
             ("name", "segments", "overtimeStartTime", "rulesEffectiveFrom", "versions[].effectiveFrom")),
    Endpoint("GET", "/api/abp/application-configuration", (), ("auth.grantedPolicies", "currentUser.id", "currentUser.userName", "currentUser.name")),

    # --- 周期状态、陈旧判定、配置巡检（hrc_get_period_status / hrc_list_setup_issues / hrc_recalculate） ---
    Endpoint("GET", "/api/attendance/periods", ("from", "to"),
             ("items[].code", "items[].dateFrom", "items[].dateTo", "items[].status", "items[].summarizedAtUtc", "items[].summarizedEmployees")),
    Endpoint("GET", "/api/attendance/periods/{code}", (),
             ("status", "configChangedSinceLastRun", "configChangedAtUtc", "importedSinceLastRun", "lastRunId",
              "summarizedAtUtc", "summarizedEmployees", "uncalculatedDays", "setupIssues",
              "lastRunStatus", "lastRunSucceeded", "lastRunFailed", "lastRunTotalDays", "issueDays", "issueEmployees",
              "dateFrom", "dateTo", "importCoverage[].kind", "importCoverage[].coveredFrom", "importCoverage[].coveredThrough",
              "importCoverage[].lastBatchId", "importCoverage[].lastBatchAtUtc", "importCoverage[].skippedNotInRoster")),
    Endpoint("GET", "/api/attendance/periods/{code}/close-readiness", (),
             ("canClose", "blockers[].kind", "blockers[].runId", "unreviewedEmployees",
              "shiftMismatchPendingEmployees", "shiftMismatchPendingDays")),
    Endpoint("GET", "/api/attendance/periods/{code}/setup-issues", ("Type", "DepartmentId", "IncludeSubDepartments", "EmployeeId"),
             ("probeFailed", "items[].type", "items[].employeeId", "items[].employeeName", "items[].employeeNo", "items[].departmentName",
              "items[].weComAccount", "items[].gapFrom", "items[].gapTo", "items[].missingDays", "items[].ruleName", "items[].assignedGroupName",
              "items[].assignedSource", "items[].rosterGroupName", "items[].seenNames", "items[].pendingRowCount", "items[].errorCode",
              "items[].conflictingRules[].targetName", "items[].conflictingRules[].attendanceGroupName", "items[].conflictingRules[].priority")),

    Endpoint("GET", "/api/attendance/periods/{code}/day-facts",
             ("DepartmentId", "IncludeSubDepartments", "AttendanceGroupId", "EmployeeIds", "SkipCount", "MaxResultCount"),
             ("totalCount", "items[].employeeId", "items[].weComAccount", "items[].departmentName", "items[].date", "items[].kind", "items[].settlementMode",
              "items[].attendanceGroupId", "items[].shiftId", "items[].decidedBy", "items[].scheduledMinutes", "items[].punchCount",
              "items[].plannedStartUtc", "items[].plannedEndUtc", "items[].expectedStartUtc", "items[].expectedEndUtc",
              "items[].firstCheckInUtc", "items[].lastCheckOutUtc",
              "items[].issueFlags", "items[].lateMinutes", "items[].earlyLeaveMinutes", "items[].absentMinutes",
              "items[].leaveMinutes", "items[].outingMinutes", "items[].businessTripMinutes", "items[].corrected")),

    # --- 读配置（hrc_describe_config，也被 hrc_preview_change 的名字解析复用） ---
    Endpoint("GET", "/api/attendance/departments", ("Filter",), ("items[].id", "items[].name", "items[].parentId")),
    Endpoint("GET", "/api/attendance/shifts", ("MaxResultCount",),
             ("items[].id", "items[].code", "items[].name", "items[].type", "items[].segments[].index", "items[].segments[].start", "items[].segments[].end",
              "items[].flexInStart", "items[].flexInEnd", "items[].lunchStart", "items[].lunchEnd", "items[].restBreaks[].start", "items[].restBreaks[].end",
              "items[].workDurationMinutes", "items[].lateToleranceMinutes", "items[].earlyLeaveToleranceMinutes")),
    Endpoint("GET", "/api/attendance/shifts/{id}", (),
             ("code", "name", "type", "lateToleranceMinutes", "earlyLeaveToleranceMinutes",
              "segments[].start", "segments[].end", "requiredPunchCount",
              "flexInStart", "flexInEnd", "workDurationMinutes", "lunchStart", "lunchEnd", "restBreaks[].start", "restBreaks[].end", "overtimeStartTime",
              "punchWindowStart", "punchWindowEnd", "rulesEffectiveFrom", "versions[].effectiveFrom", "versions[].name")),
    Endpoint("GET", "/api/attendance/attendance-groups", ("MaxResultCount",),
             ("items[].id", "items[].code", "items[].name", "items[].isActive", "items[].workPattern.type", "items[].workPattern.shiftId",
              "items[].workPattern.restDays", "items[].workPattern.altRestDays", "items[].workPattern.anchorDate",
              "items[].holidayCalendarCode", "items[].settlementMode", "items[].makeupDeadlineHours",
              "items[].lateAbsenceGraceMinutes", "items[].lateAbsenceStepMinutes", "items[].earlyLeaveAbsenceGraceMinutes",
              "items[].earlyLeaveAbsenceStepMinutes",
              "items[].monthlyOvertimeCapMinutes", "items[].generateIssues", "items[].overtimeEnabled",
              "items[].overtimeRules[].category", "items[].overtimeRules[].compensation", "items[].overtimeRules[].multiplier",
              "items[].overtimeRules[].roundingMinutes", "items[].overtimeRules[].roundingMode", "items[].overtimeRules[].dailyCapMinutes",
              "items[].overtimeRules[].minimumMinutes", "items[].overtimeRules[].roundingToleranceMinutes")),
    Endpoint("GET", "/api/attendance/employee-tags", ("MaxResultCount",),
             ("items[].id", "items[].name", "items[].isActive", "items[].memberCount", "items[].ruleCount", "items[].description")),
    Endpoint("GET", "/api/attendance/employee-tags/{id}/members", (), ("rows[].id", "rows[].employeeId", "rows[].employeeName", "rows[].weComAccount", "rows[].departmentId", "rows[].includeSubDepartments")),
    Endpoint("GET", "/api/attendance/assignment-rules", ("MaxResultCount",),
             ("items[].id", "items[].tagId", "items[].tagName", "items[].departmentId", "items[].attendanceGroupId", "items[].priority",
              "items[].includeSubDepartments", "items[].effectiveDate", "items[].expiryDate", "items[].excludedEmployeeIds")),
    Endpoint("GET", "/api/attendance/assignment-rules/{id}", (),
             ("id", "tagId", "tagName", "departmentId", "attendanceGroupId", "priority", "includeSubDepartments",
              "effectiveDate", "expiryDate", "excludedEmployeeIds")),

    # --- 「为什么在这个组」（hrc_describe_config what=employee） ---
    Endpoint("GET", "/api/attendance/assignments", ("EmployeeId", "ActiveOn", "AttendanceGroupId", "DepartmentId", "Sorting", "MaxResultCount", "SkipCount"),
             ("totalCount", "items[].source", "items[].effectiveDate", "items[].expiryDate", "items[].ruleId", "items[].attendanceGroupId",
              "items[].employeeId", "items[].employeeName", "items[].weComAccount")),
    Endpoint("GET", "/api/attendance/assignments/scenarios", ("Scenario",), ("items[].employeeId",)),

    # --- 租户设置、单据口径、企微请假类型映射（配置巡检只读） ---
    Endpoint("GET", "/api/attendance/settings", (),
             ("defaultAttendanceGroupId", "scheduleHorizonMonths", "scheduleHorizonAutoRoll", "periodStartDay", "standardWorkdayMinutes",
              "scheduleWindowToleranceHours", "halfDaySplitTime", "makeupAcceptanceDays",
              "requestAcceptanceDays", "hrRosterRootDepartment", "exemptHireDate", "exemptLeaveDate", "hrReportLateEarlyPenaltyThresholdMinutes", "hrReportLateEarlyPenaltyDays",
              "hrReportLateEarlyPenaltySecondThresholdMinutes", "hrReportLateEarlyPenaltySecondDays", "hrReportMakeupCountIncludesMissingCards",
              "hrReportFullAttendanceByWeekdayQuota", "holidaysAutoFill", "consecutiveAbsenceHintDays", "publicHolidayCountsAsAttendance", "halfDayByWorkMinutes",
              "multiSegmentWorkByOuterPunches", "segmentWorkByOnePunch", "deductRaisedLeaveFromWork", "scheduledDaysCoverWholePeriod", "scheduledDaysFollowGroupPattern",
              "leaveTypesCountedAsAttendance", "leaveTypesCountedAsAttendanceGeneralHourly", "leaveTypesCountedAsAttendanceGeneralHourlyWeekday",
              "leaveTypesCountedAsAttendanceHourly", "leaveTypesCountedAsAttendancePiece", "saturdayOvertimePayTypes")),
    Endpoint("PUT", "/api/attendance/settings", (), ()),
    Endpoint("GET", "/api/attendance/request-policies", (),
             ("items[].kind", "items[].leaveType", "items[].durationBasis", "items[].minimumMinutes", "items[].roundingMinutes",
              "items[].roundingMode", "items[].deductLunch", "items[].unit", "items[].minimumHalfDays", "items[].countOutsideShift", "items[].id")),
    Endpoint("PUT", "/api/attendance/request-policies/{id}", (), ()),
    Endpoint("GET", "/api/attendance/import-mappings/leave-types", (), ("map",)),

    # --- 分配规则：创建 / 更新 / 出路 A·B·C（hrc_preview_change 的 assignment_rule_*） ---
    Endpoint("POST", "/api/attendance/assignment-rules/preview", (), _EXPANSION_FIELDS),
    Endpoint("POST", "/api/attendance/assignment-rules", (), ()),
    Endpoint("PUT", "/api/attendance/assignment-rules/{id}", (), ()),
    Endpoint("POST", "/api/attendance/assignment-rules/{id}/prioritise/preview", (), _EXPANSION_FIELDS),
    Endpoint("POST", "/api/attendance/assignment-rules/{id}/prioritise", (), ()),
    Endpoint("GET", "/api/attendance/assignment-rules/{id}/members", (), ("assigned[].employeeId", "excluded[].employeeId", "excluded[].employeeName", "excluded[].weComAccount")),

    # --- 标签（hrc_preview_change 的 tag_*） ---
    Endpoint("POST", "/api/attendance/employee-tags", (), ()),
    Endpoint("POST", "/api/attendance/employee-tags/{id}/update/preview", (), _EXPANSION_FIELDS),
    Endpoint("PUT", "/api/attendance/employee-tags/{id}", (), ()),
    Endpoint("POST", "/api/attendance/employee-tags/{id}/members/employees/preview", (), _EXPANSION_FIELDS),
    Endpoint("POST", "/api/attendance/employee-tags/{id}/members/employees", (), ()),
    Endpoint("POST", "/api/attendance/employee-tags/{id}/members/departments/preview", (), _EXPANSION_FIELDS),
    Endpoint("POST", "/api/attendance/employee-tags/{id}/members/departments", (), ()),
    Endpoint("POST", "/api/attendance/employee-tags/{id}/members/remove/preview", (), _EXPANSION_FIELDS),
    Endpoint("POST", "/api/attendance/employee-tags/{id}/members/remove", (), ()),

    # --- 手工分配（hrc_preview_change 的 assignment_batch，出路 D） ---
    Endpoint("POST", "/api/attendance/assignments/batch/preview", (), _BATCH_FIELDS),
    Endpoint("POST", "/api/attendance/assignments/batch", (), ()),

    # --- 考勤组 / 班次更新（hrc_preview_change 的 attendance_group_update / shift_update） ---
    Endpoint("POST", "/api/attendance/attendance-groups/{id}/update/preview", (), _CONFIG_IMPACT_FIELDS),
    Endpoint("PUT", "/api/attendance/attendance-groups/{id}", (), ()),
    Endpoint("POST", "/api/attendance/shifts/{id}/update/preview", (), _CONFIG_IMPACT_FIELDS),
    Endpoint("PUT", "/api/attendance/shifts/{id}", (), ()),
    Endpoint("DELETE", "/api/attendance/attendance-groups/{id}/version", ("effectiveFrom", "undatedVersion"), ("items[].periodCode",)),
    Endpoint("DELETE", "/api/attendance/shifts/{id}/version", ("effectiveFrom", "undatedVersion"), ("items[].periodCode",)),

    # --- 考勤组 / 班次新建（hrc_preview_change 的 attendance_group_create / shift_create，影响面恒为空，不经 preview 端点） ---
    Endpoint("POST", "/api/attendance/attendance-groups", (), ()),
    Endpoint("POST", "/api/attendance/shifts", (), ()),

    # --- 离职登记（hrc_preview_change 的 termination） ---
    Endpoint("GET", "/api/attendance/employees/{id}/termination/preview", ("leaveDate",),
             ("schedulesRemoved", "absentDaysCleared", "closedDays", "closedPeriodCodes")),
    Endpoint("POST", "/api/attendance/employees/{id}/termination", (), ()),

    # --- 人工纠正（hrc_preview_change 的 correction_*） ---
    Endpoint("POST", "/api/attendance/corrections/preview", (), _CORRECTION_PREVIEW_FIELDS),
    Endpoint("POST", "/api/attendance/corrections", (), ("id", "kind", "dateFrom", "dateTo", "detail")),
    Endpoint("GET", "/api/attendance/punches", ("EmployeeId", "From", "To", "SkipCount", "MaxResultCount", "Sorting"),
             ("totalCount", "items[].id", "items[].punchTimeUtc", "items[].source", "items[].kind")),
    # --- 确认无误（hrc_preview_change 的 correction_confirm） ---
    Endpoint("POST", "/api/attendance/corrections/confirm/preview", (),
             ("confirmable[].date", "confirmable[].issueFlags", "confirmable[].verdict", "skipped[].date", "skipped[].reason")),
    Endpoint("POST", "/api/attendance/corrections/confirm", (), ("confirmedCount", "dates")),
    # --- 批量补卡（hrc_preview_change 的 bulk_makeup） ---
    Endpoint("POST", "/api/attendance/periods/{code}/bulk-makeup/preview-entries", (),
             ("cards", "people", "days", "skipped[].row", "skipped[].column", "skipped[].reason", "errors[].row", "errors[].column", "errors[].message")),
    Endpoint("POST", "/api/attendance/periods/{code}/bulk-makeup/import-entries", (), ("cards", "people", "days")),
    # --- 作废纠正（hrc_preview_change 的 correction_revoke） ---
    Endpoint("GET", "/api/attendance/corrections/by-employee/{employeeId}", ("from", "to"),
             ("items[].id", "items[].kind", "items[].status", "items[].dateFrom", "items[].dateTo", "items[].detail", "items[].creationTime",
              "items[].reason", "items[].revokedReason", "items[].revokedBy", "items[].punchAtLocal")),
    Endpoint("POST", "/api/attendance/corrections/{id}/revoke/preview", (), _CORRECTION_PREVIEW_FIELDS),
    Endpoint("POST", "/api/attendance/corrections/{id}/revoke", (), ("id", "status")),
    Endpoint("POST", "/api/attendance/corrections/confirm/revoke/preview", (),
             ("revocable[].date", "revocable[].correctionId", "revocable[].verdict", "revocable[].confirmedByName",
              "revocable[].confirmedAtUtc", "skipped[].date", "skipped[].reason")),
    Endpoint("POST", "/api/attendance/corrections/confirm/revoke", (), ("revokedCount", "dates")),
    # --- 调班 / 换休（hrc_preview_change 的 schedule_override） ---
    Endpoint("POST", "/api/attendance/schedule-overrides/batch/preview", (),
             ("days[].employeeId", "days[].employeeName", "days[].weComAccount", "days[].date",
              "days[].fromKind", "days[].fromShiftName", "days[].toKind", "days[].toShiftName",
              "days[].changed", "days[].calculated", "days[].closed", "days[].unresolved",
              "changedDays", "unchangedDays", "closedDays", "calculatedDays", "unresolvedDays", "employees")),
    Endpoint("POST", "/api/attendance/schedule-overrides/batch", (), ("items[].id",)),

    # --- 节假日日历（hrc_preview_change 的 holiday_calendar_*） ---
    Endpoint("GET", "/api/attendance/holiday-calendars", ("Code", "Year", "MaxResultCount"),
             ("items[].id", "items[].code", "items[].year", "items[].name", "items[].isActive", "items[].isDefault",
              "items[].entries[].date", "items[].entries[].type", "items[].entries[].description", "items[].entries[].source",
              "items[].exclusions")),
    Endpoint("POST", "/api/attendance/holiday-calendars", (), ("id", "code", "year", "name")),
    Endpoint("POST", "/api/attendance/holiday-calendars/{id}/entries/preview", (), _CONFIG_IMPACT_FIELDS),
    Endpoint("PUT", "/api/attendance/holiday-calendars/{id}/entries", (), ()),

    # --- 重算 / 结算（hrc_recalculate，含只汇总） ---
    Endpoint("POST", "/api/attendance/periods/{code}/recalculate", (), ("id",)),
    Endpoint("GET", "/api/attendance/recalculation-runs/{id}", (),
             ("id", "status", "totalDays", "succeeded", "skipped", "failed", "completedAtUtc",
              "failedItems[].employeeName", "failedItems[].date", "failedItems[].errorCode")),
    Endpoint("POST", "/api/attendance/periods/{code}/summarize", (), ("employees", "changed", "uncalculatedDays")),

    # --- 结果、解释与异常（hrc_get_employee_period / hrc_explain_day / hrc_list_period_issues / hrc_classify_employee_issues / hrc_reconcile_metrics） ---
    Endpoint("GET", "/api/attendance/periods/{code}/employees/{employeeId}", (),
             ("period.code", "period.dateFrom", "period.dateTo", "period.status", "isSnapshot",
              "employment.hireDate", "employment.leaveDate", "employment.status",
              "summary.employeeNo", "summary.employeeName", "summary.weComAccount", "summary.departmentName",
              "summary.attendanceGroupName", "summary.scheduledDays", "summary.calculatedDays", "summary.issueDays",
              "summary.totalWorkMinutes", "summary.absentMinutes", "summary.absentDays", "summary.leaveMinutes",
              "summary.leaveDays", "summary.outingMinutes", "summary.outingDays", "summary.businessTripMinutes",
              "summary.businessTripDays", "summary.actualWorkDays", "summary.publicHolidayDays", "summary.creditedLeaveDays", "summary.totalAttendanceDays", "summary.notEmployedDays", "summary.scheduleAdjustmentDays", "summary.paidRestDays", "summary.lateCount", "summary.lateMinutes",
              "summary.earlyLeaveCount", "summary.earlyLeaveMinutes", "summary.missingCheckInCount",
              "summary.missingCheckOutCount", "summary.overtimeMinutes", "summary.settlementMode",
              "summary.leaveByType[].leaveType", "summary.leaveByType[].minutes", "summary.leaveByType[].days",
              "summary.shiftMismatchPendingDays", "summary.isSnapshot",
              "summary.reportFigures.sheet", "summary.reportFigures.scheduledDays", "summary.reportFigures.actualDays",
              "summary.reportFigures.totalDays", "summary.reportFigures.absenceDays", "summary.reportFigures.weekdayScheduledDays",
              "summary.reportFigures.weekdayActualDays", "summary.reportFigures.weekdayAbsenceDays", "summary.reportFigures.penaltyDays",
              "days[].date", "days[].kind", "days[].shiftName", "days[].calculated", "days[].calculatedReason",
              "days[].settlementMode", "days[].assignedGroupName", "days[].assignedSource",
              "days[].segments[].index", "days[].segments[].plannedStartLocal", "days[].segments[].plannedEndLocal",
              "days[].segments[].expectedStartLocal", "days[].segments[].expectedEndLocal",
              "days[].segments[].checkInLocal", "days[].segments[].checkOutLocal",
              "days[].segments[].arrivalDelayMinutes", "days[].segments[].departureAdvanceMinutes",
              "days[].segments[].lateMinutes", "days[].segments[].earlyLeaveMinutes", "days[].segments[].absentMinutes",
              "days[].segments[].lateFoldedIntoAbsence", "days[].segments[].earlyLeaveFoldedIntoAbsence",
              "days[].segments[].flags",
              "days[].totalWorkMinutes", "days[].overtimeMinutes", "days[].lateMinutes", "days[].earlyLeaveMinutes", "days[].absentMinutes",
              "days[].leaveMinutes", "days[].outingMinutes", "days[].businessTripMinutes",
              "days[].issueFlags", "days[].warnings", "days[].requests",
              "days[].rawFigures.absentMinutes", "days[].rawFigures.issueFlags",
              "days[].correctionId", "days[].corrections[].id", "days[].corrections[].kind", "days[].corrections[].status",
              "days[].corrections[].detail", "days[].corrections[].reason", "days[].corrections[].creatorName",
              "days[].corrections[].creationTime", "days[].corrections[].revokedBy", "days[].corrections[].revokedReason",
              "days[].requestDetails[].kind", "days[].requestDetails[].leaveType", "days[].requestDetails[].status",
              "days[].requestDetails[].dateFrom", "days[].requestDetails[].dateTo", "days[].requestDetails[].statedText",
              "days[].requestDetails[].reason", "days[].requestDetails[].approvalComment", "days[].requestDetails[].manual",
              "days[].requestDetails[].granularity", "days[].requestDetails[].startLocal", "days[].requestDetails[].endLocal",
              "days[].requestDetails[].startPart", "days[].requestDetails[].endPart", "days[].requestDetails[].dayStartLocal",
              "days[].requestDetails[].dayEndLocal", "days[].requestDetails[].effectiveMinutes",
              "days[].appliedRequests[].requestId", "days[].appliedRequests[].kind", "days[].appliedRequests[].effectiveMinutes",
              "days[].appliedRequests[].effectiveDays",
              "days[].appliedRequests[].rawMinutes", "days[].appliedRequests[].leaveType",
              "days[].appliedRequests[].adjustment.reasons", "days[].appliedRequests[].adjustment.minimumMinutes",
              "days[].appliedRequests[].adjustment.roundingMinutes", "days[].appliedRequests[].adjustment.roundingMode",
              "days[].appliedRequests[].adjustment.chainMinutes",
              "days[].appliedRequests[].adjustment.startLocal", "days[].appliedRequests[].adjustment.endLocal",
              "days[].punches[].id", "days[].punches[].atLocal", "days[].punches[].source", "days[].punches[].kind",
              "days[].punches[].voided", "days[].punches[].weComMark", "days[].punches[].superseded")),
    Endpoint("GET", "/api/attendance/issues",
             ("From", "To", "EmployeeId", "DepartmentId", "IncludeSubDepartments", "AttendanceGroupId",
              "IssueTypes", "Reviewed", "Status", "MaxResultCount", "SkipCount"),
             ("totalCount", "items[].employeeId", "items[].employeeName", "items[].weComAccount",
              "items[].departmentName", "items[].attendanceGroupName", "items[].date", "items[].issueFlags",
              "items[].absentMinutes", "items[].lateMinutes", "items[].earlyLeaveMinutes",
              "items[].makeupDeadlineUtc", "items[].status", "items[].reviewed", "items[].reviewKind")),
    Endpoint("GET", "/api/attendance/issues/by-employee",
             ("From", "To", "DepartmentId", "IncludeSubDepartments", "AttendanceGroupId",
              "IssueTypes", "Reviewed", "Filter", "MaxResultCount", "SkipCount"),
             ("totalCount", "items[].employeeId", "items[].employeeNo", "items[].employeeName",
              "items[].weComAccount", "items[].departmentName", "items[].attendanceGroupName",
              "items[].issueDays", "items[].reviewedDays", "items[].confirmedDays", "items[].unreviewedDays", "items[].absentDays",
              "items[].lateDays", "items[].earlyLeaveDays", "items[].missingCheckInDays",
              "items[].missingCheckOutDays", "items[].shiftMismatchDays")),

    # --- 被申请口径折算的假勤（hrc_list_adjusted_requests） ---
    Endpoint("GET", "/api/attendance/periods/{code}/adjusted-requests",
             ("DepartmentId", "IncludeSubDepartments", "MaxResultCount", "SkipCount", "Category"),
             ("totalCount", "items[].employeeId", "items[].employeeName", "items[].weComAccount", "items[].departmentName",
              "items[].date", "items[].requestId", "items[].kind", "items[].leaveType", "items[].rawMinutes",
              "items[].effectiveMinutes", "items[].adjustment.reasons", "items[].adjustment.minimumMinutes",
              "items[].adjustment.roundingMinutes", "items[].adjustment.roundingMode", "items[].adjustment.chainMinutes",
              "items[].adjustment.startLocal", "items[].adjustment.endLocal",
              "items[].requestDateFrom", "items[].requestDateTo", "items[].statedText")),

    # --- 导出（hrc_export） ---
    # 四个端点都返回文件流，没有 JSON 字段可核对，response 留空元组；check-contract.py 对空元组
    # 直接判定「无缺字段」，不会因为响应是二进制而误报。
    Endpoint("GET", "/api/attendance/periods/{code}/export",
             ("DepartmentIds", "IncludeSubDepartments", "AttendanceGroupId", "EmployeeId", "Format"), ()),
    Endpoint("GET", "/api/attendance/periods/{code}/issues/export",
             ("DepartmentId", "IncludeSubDepartments", "AttendanceGroupId", "EmployeeId", "IssueTypes", "Reviewed", "Status"), ()),
    Endpoint("GET", "/api/attendance/periods/{code}/setup-issues/export", (), ()),
    Endpoint("GET", "/api/attendance/corrections/export/{periodCode}", (), ()),

    # --- 没排上班却打卡（hrc_get_day_roster） ---
    Endpoint("GET", "/api/attendance/punches/unscheduled", ("Dates", "DepartmentId"),
             ("items[].date", "items[].employeeId", "items[].employeeName", "items[].weComAccount", "items[].departments",
              "items[].attendanceGroupName", "items[].scheduleKind", "items[].punchCount", "items[].punchTimesLocal",
              "items[].review")),
    # --- 排班异常（hrc_export） ---
    Endpoint("GET", "/api/attendance/periods/{code}/schedule-anomalies/summary", (),
             ("people", "offSchedulePeople", "offScheduleReviewedPeople", "shiftMismatchPeople")),
    Endpoint("GET", "/api/attendance/periods/{code}/schedule-anomalies/export", (), ()),
    # --- 批量导入（hrc_bulk_import） ---
    Endpoint("GET", "/api/attendance/bulk-imports/active", (), _BULK_TASK_FIELDS),
    Endpoint("GET", "/api/attendance/bulk-imports/{id}", (), _BULK_TASK_FIELDS),
    Endpoint("GET", "/api/attendance/bulk-imports", ("MaxResultCount", "SkipCount"), ("items[].id", "items[].creatorId", "items[].creationTime")),
    Endpoint("POST", "/api/attendance/bulk-imports", (), ("id",)),
    Endpoint("PUT", "/api/attendance/bulk-imports/{id}/options", (), ("id", "status")),
    Endpoint("PUT", "/api/attendance/bulk-imports/{id}/items/{itemId}", (), ("id", "status")),
    Endpoint("POST", "/api/attendance/bulk-imports/{id}/start", (), ("id", "status")),
    Endpoint("POST", "/api/attendance/bulk-imports/{id}/discard", (), ("id", "status")),

    # --- 整张企微月报逐人对账（hrc_reconcile_metrics 的 people 模式） ---
    Endpoint("GET", "/api/attendance/periods/{code}/summaries", ("SkipCount", "MaxResultCount"),
             ("totalCount", "items[].employeeId", "items[].weComAccount", "items[].employeeName", "items[].departmentName",
              "items[].scheduledDays", "items[].actualWorkDays", "items[].publicHolidayDays", "items[].creditedLeaveDays", "items[].totalAttendanceDays", "items[].notEmployedDays", "items[].scheduleAdjustmentDays", "items[].paidRestDays", "items[].totalWorkMinutes", "items[].lateMinutes",
              "items[].earlyLeaveMinutes", "items[].absentMinutes", "items[].missingCheckInCount", "items[].missingCheckOutCount",
              "items[].makeupCount", "items[].outingMinutes", "items[].businessTripDays", "items[].businessTripMinutes",
              "items[].settlementMode", "items[].leaveByType[].leaveType", "items[].leaveByType[].minutes", "items[].leaveByType[].days",
              "items[].overtimeMinutes")),
)
