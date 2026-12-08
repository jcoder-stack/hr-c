import json

import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import preview_change

BASE = "http://host:8080"
PERIODS = [{"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0}]
GROUPS = {"items": [{"id": "g1", "code": "G1", "name": "大小周考勤"}, {"id": "g2", "code": "G2", "name": "产品A考勤"}], "totalCount": 2}
TAGS = {"items": [{"id": "t1", "name": "三班倒", "isActive": True}, {"id": "t2", "name": "夜班组", "isActive": True}], "totalCount": 2}
EMPS = {"items": [{"id": "e1", "name": "张三", "status": 0, "externalIds": [{"provider": 0, "value": "zhangsan"}], "departments": []}], "totalCount": 1}
PLAN_OK = {"created": 1, "updated": 0, "closed": 0, "changes": [{"employeeId": "e1", "employeeName": "张三", "employeeNo": "E001", "weComAccount": "zhangsan", "kind": 0, "toGroupName": "大小周考勤", "from": "2026-09-10", "to": None, "reason": 0}],
           "conflicts": [], "overriddenMoreSpecificRules": 0, "newConflictEmployees": 0}
PLAN_CONFLICT = {**PLAN_OK, "conflicts": [{"employeeId": "e1", "employeeName": "张三", "employeeNo": "E001", "weComAccount": "zhangsan", "rules": [
    {"ruleId": None, "targetName": "三班倒", "attendanceGroupName": "大小周考勤", "priority": 0, "isTarget": True},
    {"ruleId": "r2", "targetName": "夜班组", "attendanceGroupName": "产品A考勤", "priority": 0, "isTarget": False}]}], "newConflictEmployees": 1}

GROUP = {"id": "g1", "code": "G1", "name": "大小周考勤", "isActive": True, "workPattern": {"type": 1, "shiftId": "s1", "restDays": [0, 6], "altRestDays": [0], "sequence": [], "anchorDate": None, "rotationWeeks": None},
         "holidayCalendarCode": "CN", "monthlyOvertimeCapMinutes": None, "makeupDeadlineHours": 72, "generateIssues": True, "settlementMode": 0,
         "lateAbsenceGraceMinutes": 60, "lateAbsenceStepMinutes": None, "earlyLeaveAbsenceGraceMinutes": None, "earlyLeaveAbsenceStepMinutes": None, "overtimeRules": [],
         "shiftMatch": {"candidates": [{"shiftId": "s1", "windowStart": "04:30:00", "windowEnd": "18:00:00"}, {"shiftId": "s2", "windowStart": "18:00:00", "windowEnd": "1.04:30:00"}]},
         "rulesEffectiveFrom": None, "versions": [{"effectiveFrom": None, "name": "大小周考勤"}],
         "creationTime": "2026-01-01T00:00:00Z", "recalculationSkipped": []}

def common(mock_api):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=GROUPS))
    mock_api.get("/api/attendance/employee-tags").mock(return_value=httpx.Response(200, json=TAGS))
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json=EMPS))


async def test_rule_create_without_conflict_issues_a_token(mock_api):
    common(mock_api)
    route = mock_api.post("/api/attendance/assignment-rules/preview").mock(return_value=httpx.Response(200, json=PLAN_OK))
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "assignment_rule_create", "params": {"attendance_group": "大小周考勤", "target_tag": "三班倒", "effective_date": "2026-09-10"}})

    body = route.calls.last.request.content
    assert b'"tagId":"t1"' in body and b'"attendanceGroupId":"g1"' in body and b'"id":null' in body
    s = out.structured
    assert s["blockedByConflicts"] is False and s["previewToken"]
    entry = preview_change.STORE.take(s["previewToken"])
    assert entry.kind == "assignment_rule_create" and entry.payload["tagId"] == "t1"
    assert "hrc_apply_change" in out.text


async def test_rule_create_with_conflict_is_blocked_and_offers_four_ways_out(mock_api):
    common(mock_api)
    mock_api.post("/api/attendance/assignment-rules/preview").mock(return_value=httpx.Response(200, json=PLAN_CONFLICT))
    mock_api.get("/api/attendance/assignment-rules").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "r2", "tagId": "t2", "tagName": "夜班组", "attendanceGroupId": "g2", "priority": 0, "effectiveDate": "2026-01-01", "expiryDate": None, "includeSubDepartments": False}], "totalCount": 1}))
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "assignment_rule_create", "params": {"attendance_group": "大小周考勤", "target_tag": "三班倒", "effective_date": "2026-09-10"}})

    s = out.structured
    assert s["blockedByConflicts"] is True and "previewToken" not in s
    for way in ("priority", "assignment_rule_exclude", "assignment_batch"):
        assert way in out.text
    assert "assignment_rule_prioritise" not in out.text
    assert "r2" not in out.text
    assert "hrc_apply_change" not in out.text


async def test_tag_deactivation_in_use_is_refused_with_the_live_rules(mock_api):
    common(mock_api)
    mock_api.post("/api/attendance/employee-tags/t2/update/preview").mock(return_value=httpx.Response(400, json={"error": {"code": "Attendance:010310", "message": "标签仍被规则引用"}}))
    mock_api.get("/api/attendance/assignment-rules").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "r2", "tagId": "t2", "tagName": "夜班组", "attendanceGroupId": "g2", "priority": 0, "effectiveDate": "2026-01-01", "expiryDate": None, "isTagTarget": True, "excludedEmployeeIds": []},
        {"id": "r3", "tagId": "t2", "tagName": "夜班组", "attendanceGroupId": "g2", "priority": 0, "effectiveDate": "2019-01-01", "expiryDate": "2020-01-01", "isTagTarget": True, "excludedEmployeeIds": []}], "totalCount": 2}))
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "tag_update", "params": {"tag": "夜班组", "is_active": False}})

    assert out.structured["blockedByConflicts"] is False and out.structured.get("refused") is True and "previewToken" not in out.structured
    assert "产品A考勤" in out.text and "010310" not in out.text and "Attendance:" not in out.text
    assert len(out.structured["impact"]["liveRules"]) == 1


async def test_ambiguous_name_stops_without_calling_the_backend(mock_api):
    common(mock_api)
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [EMPS["items"][0], {**EMPS["items"][0], "id": "e2", "externalIds": [{"provider": 0, "value": "zhangsan2"}]}], "totalCount": 2}))
    route = mock_api.post("/api/attendance/employee-tags/t1/members/employees/preview")
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "tag_add_employees", "params": {"tag": "三班倒", "employees": ["张三"]}})

    assert out.structured["outcome"] == "unresolved" and "2 个人" in out.text and route.call_count == 0


_DAY_BEFORE = {"issueFlags": 8, "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0}
_ITEM = {"id": "c1", "kind": 4, "status": 0, "dateFrom": "2026-09-04", "dateTo": "2026-09-04", "detail": "确认无误：缺下班卡", "creationTime": "2026-09-05T01:00:00Z"}


async def test_correction_previews_promise_recalculation_only_when_numbers_change(mock_api):
    # 纠正由后端自动重算，不让 HR 去 hrc_recalculate；确认无误只改复核状态，不提重算；整批撤销确认对班次不符的天会重算
    common(mock_api)
    mock_api.post("/api/attendance/corrections/preview").mock(return_value=httpx.Response(200, json={
        "days": [{"date": "2026-08-04", "before": {**_DAY_BEFORE, "issueFlags": 16, "absentMinutes": 90}, "after": {**_DAY_BEFORE, "issueFlags": 0}, "changed": True}],
        "suggestedDuration": None, "suggestedUnit": None, "totalAppliedMinutes": 90}))
    mock_api.post("/api/attendance/corrections/confirm/preview").mock(return_value=httpx.Response(200, json={
        "confirmable": [{"date": "2026-08-04", "issueFlags": 8, "lateMinutes": 0, "earlyLeaveMinutes": 0, "absentMinutes": 0, "verdict": "缺下班卡"}], "skipped": []}))
    mock_api.post("/api/attendance/corrections/confirm/revoke/preview").mock(return_value=httpx.Response(200, json={
        "revocable": [{"date": "2026-08-04", "correctionId": "c1", "verdict": "缺下班卡"}], "skipped": []}))
    by_employee = mock_api.get("/api/attendance/corrections/by-employee/e1")
    revoke = mock_api.post("/api/attendance/corrections/c1/revoke/preview")
    preview_change.STORE = PreviewStore()

    async def run(kind, params):
        out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": kind, "params": params})
        assert out.structured["outcome"] == "previewed" and out.structured["previewToken"], kind
        assert "hrc_recalculate" not in out.text, kind
        return out

    excused = await run("correction_excuse_day", {"employee": "张三", "date": "2026-08-04", "excused_flags": ["旷工"], "reason": "系统故障导致漏打卡"})
    assert "自动重算" in excused.text
    confirmed = await run("correction_confirm", {"employee": "张三", "period": "2026-08", "reason": "已核对，确实是忘记打下班卡"})
    assert "重算" not in confirmed.text and "不改任何数字" in confirmed.text
    # 整批撤销会连确认排班一起撤并重算，班次与打卡不符的天回到待处理；不能再说撤销不改任何数字
    revoked = await run("correction_confirm_revoke", {"employee": "张三", "period": "2026-08", "reason": "整月确认错了，先撤回再逐天看"})
    assert "不改任何数字" not in revoked.text and "回到待处理" in revoked.text

    revoke_params = {"employee": "张三", "date": "2026-09-04", "reason": "确认错了，撤销这次确认"}
    by_employee.mock(return_value=httpx.Response(200, json={"items": [_ITEM]}))
    revoke.mock(return_value=httpx.Response(200, json={"days": [{"date": "2026-09-04", "before": _DAY_BEFORE, "after": _DAY_BEFORE, "changed": False}],
                                                       "suggestedDuration": None, "suggestedUnit": None, "totalAppliedMinutes": 0, "reviewOnly": True}))
    review_only = await run("correction_revoke", revoke_params)
    assert review_only.structured["impact"]["reviewOnly"] is True and "重算" not in review_only.text

    by_employee.mock(return_value=httpx.Response(200, json={"items": [{**_ITEM, "kind": 3, "detail": "豁免当天判定"}]}))
    revoke.mock(return_value=httpx.Response(200, json={"days": [{"date": "2026-09-04", "before": {**_DAY_BEFORE, "issueFlags": 0}, "after": _DAY_BEFORE, "changed": True}],
                                                       "suggestedDuration": None, "suggestedUnit": None, "totalAppliedMinutes": 0, "reviewOnly": False}))
    assert "自动重算" in (await run("correction_revoke", revoke_params)).text


async def test_confirm_with_schedule_confirmation_does_not_promise_unchanged_numbers(mock_api):
    # 班次与打卡不符的天确认后按排班重算、计入出勤，依据里不能再说「不改任何数字」
    common(mock_api)
    mock_api.post("/api/attendance/corrections/confirm/preview").mock(return_value=httpx.Response(200, json={
        "confirmable": [{"date": "2026-08-04", "verdict": "迟到 7 分钟", "confirmsSchedule": True}], "skipped": []}))
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "correction_confirm",
                                                         "params": {"employee": "张三", "period": "2026-08", "reason": "排班没错，按排班计入"}})

    assert out.structured["outcome"] == "previewed"
    assert "不改任何数字" not in out.text and "计入出勤" in out.text


async def test_unknown_params_are_named_with_the_full_spec_before_any_backend_call(mock_api):
    # 模型猜错参数名时一次说全：哪几个不认识、这类改动该怎么写，免得一次改一个地试
    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "holiday_calendar_entries_update",
                                                         "params": {"calendar_code": "DEFAULT", "year": 2026, "entries": []}})
    assert out.is_error and out.structured["outcome"] == "bad_params"
    assert "calendar_code" in out.text and "entries" in out.text and "set?" in out.text

    # 缺必填参数时同样把不认识的参数和写法一起给出
    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "schedule_override",
                                                         "params": {"group": "考勤组1", "date": "2026-09-27"}})
    assert out.is_error and "group" in out.text and "date_from" in out.text and "groups[]" in out.text
    assert not mock_api.calls


async def test_empty_params_return_the_spec_without_an_error(mock_api):
    # 缺必填参数的空 params 是在问写法：照常返回写法，不当成失败，也不打后端
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": []}))
    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "schedule_override", "params": {}})
    assert not out.is_error and out.structured["outcome"] == "params_doc" and "previewToken" not in out.structured
    assert "date_from" in out.text


def test_every_kind_documents_its_params():
    for kind in preview_change.REGISTRY.values():
        allowed = preview_change.allowed_params(kind.params_doc)
        # None 表示这类改动接受说明里列不全的字段（如「任意上述字段」），不做多余参数检查
        assert allowed is None or allowed, kind.name
    assert preview_change.allowed_params(preview_change.REGISTRY["schedule_override"].params_doc) == {
        "scope", "employees", "groups", "date_from", "date_to", "kind", "shift", "reason"}


async def test_group_update_merges_current_values_and_only_changes_what_was_asked(mock_api):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [GROUP], "totalCount": 1}))
    mock_api.get("/api/attendance/attendance-groups/g1").mock(return_value=httpx.Response(200, json=GROUP))
    route = mock_api.post("/api/attendance/attendance-groups/g1/update/preview").mock(return_value=httpx.Response(200, json={"changedFields": ["MakeupDeadlineHours"], "days": 0, "employees": 0, "from": None, "to": None}))
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "attendance_group_update", "params": {"group": "大小周考勤", "changes": {"makeup_deadline_hours": None}}})

    sent = json.loads(route.calls.last.request.content)
    assert sent["makeupDeadlineHours"] is None and sent["lateAbsenceGraceMinutes"] == 60 and sent["recalculateAfterSave"] is False
    # 请求体整份替换这一版：按打卡匹配不在这次改动里，也必须原样带回，否则后端把它当成关掉
    assert sent["shiftMatch"] == GROUP["shiftMatch"] and sent["effectiveFrom"] is None and sent["undatedVersion"] is False
    assert "creationTime" not in sent and "recalculationSkipped" not in sent
    entry = preview_change.STORE.take(out.structured["previewToken"])
    assert entry.payload["groupId"] == "g1" and entry.payload["body"]["recalculateAfterSave"] is False


async def test_batch_with_rejections_is_blocked(mock_api):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [GROUP], "totalCount": 1}))
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [{"id": "e1", "name": "张三", "status": 0, "externalIds": [{"provider": 0, "value": "zhangsan"}], "departments": []}], "totalCount": 1}))
    mock_api.post("/api/attendance/assignments/batch/preview").mock(return_value=httpx.Response(200, json={"create": [], "truncateManual": [], "deleteManual": [], "postponeManual": [], "splitManual": [], "overrideRule": [], "overrideRuleEmployeeCount": 0,
        "rejected": [{"employeeId": "e1", "employeeName": "张三", "employeeNo": "zhangsan", "attendanceGroupName": "大小周考勤", "effectiveDate": "2026-09-01", "expiryDate": None}]}))
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "assignment_batch", "params": {"employees": ["zhangsan"], "attendance_group": "大小周考勤", "effective_date": "2026-09-01"}})

    assert out.structured["outcome"] == "blocked" and "previewToken" not in out.structured


async def test_creation_kind_preview_has_no_recalculation_hint(mock_api):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS}))
    mock_api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json={"standardWorkdayMinutes": 480}))
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "shift_create", "params": {
        "code": "S1", "name": "固定班", "type": "固定班",
        "late_tolerance_minutes": 5, "early_leave_tolerance_minutes": 10,
        "segments": [{"start": "08:00", "end": "12:00"}],
    }})

    assert out.structured["previewToken"] and "hrc_recalculate" not in out.text


async def test_termination_preview_echoes_and_warns_about_closed_periods(mock_api):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS}))
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [{"id": "e1", "name": "张三", "status": 0, "externalIds": [{"provider": 0, "value": "zhangsan"}], "departments": [{"departmentId": "d", "path": ["公司", "研发中心"]}]}], "totalCount": 1}))
    mock_api.get("/api/attendance/employees/e1/termination/preview").mock(return_value=httpx.Response(200, json={"schedulesRemoved": 12, "absentDaysCleared": 0, "closedDays": 20, "closedPeriodCodes": ["2026-08"]}))
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "termination", "params": {"employee": "zhangsan", "leave_date": "2026-09-11"}})

    assert out.structured["previewToken"] and "2026-09-11" in out.text and "2026-08" in out.text
    assert preview_change.STORE.take(out.structured["previewToken"]).payload == {"employeeId": "e1", "body": {"leaveDate": "2026-09-11"}}
