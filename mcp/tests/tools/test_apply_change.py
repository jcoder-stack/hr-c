import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import apply_change, preview_change

BASE = "http://host:8080"


def store_with(kind, payload, summary):
    store = PreviewStore(); apply_change.STORE = preview_change.STORE = store
    return store.issue(kind, payload, summary)


async def test_missing_or_used_token_is_refused_without_hints(mock_api):
    apply_change.STORE = PreviewStore()
    out = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": "nope"})
    assert out.is_error is True and "必须先预览" in out.text and "hrc_preview_change" in out.text
    for hint in ("绕", "跳过", "force", "skip"):
        assert hint not in out.text


async def test_apply_executes_the_registered_kind_and_lists_months(mock_api):
    route = mock_api.post("/api/attendance/assignment-rules").mock(return_value=httpx.Response(200, json={"id": "r9", "tagName": "三班倒"}))
    tok = store_with("assignment_rule_create", {"tagId": "t1", "attendanceGroupId": "g1", "effectiveDate": "2026-09-10"}, {"months": {"open": [{"code": "2026-09", "employees": 3, "days": 63}], "closed": ["2026-08"]}})

    out = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": tok})

    assert route.call_count == 1 and out.structured["applied"] is True and out.structured["changeKind"] == "assignment_rule_create"
    assert "2026-09" in out.text and "hrc_recalculate" in out.text
    assert "r9" not in out.text and "id" not in out.structured["result"] and out.structured["result"]["tagName"] == "三班倒"
    # 令牌只能用一次
    assert (await apply_change.run(HrcApi(BASE), "tok", {"preview_token": tok})).is_error is True
    assert route.call_count == 1


async def test_backend_rejection_voids_the_token_and_says_so(mock_api):
    mock_api.post("/api/attendance/employee-tags/t1/members/employees").mock(return_value=httpx.Response(400, json={"error": {"code": "Attendance:010313", "message": "标签已停用"}}))
    tok = store_with("tag_add_employees", {"tagId": "t1", "employeeIds": ["e1"]}, {"months": {"open": [], "closed": []}})

    out = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": tok})

    assert out.is_error is True and "标签已停用" in out.text and "重新预览" in out.text and "010313" not in out.text


async def test_no_recalculation_hint_when_no_open_month_is_affected(mock_api):
    mock_api.post("/api/attendance/employee-tags").mock(return_value=httpx.Response(200, json={"id": "tag9", "name": "新标签"}))
    tok = store_with("tag_create", {"name": "新标签"}, {"months": {"open": [], "closed": ["2026-08"]}})

    out = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": tok})

    assert "hrc_recalculate" not in out.text and "2026-08" in out.text


async def test_no_recalculation_hint_when_preview_marked_the_impact_empty(mock_api):
    route = mock_api.post("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"id": "sh1", "code": "S1", "name": "固定班"}))
    tok = store_with("shift_create", {"body": {"code": "S1", "name": "固定班"}}, {"needsRecalculation": False, "emptyImpact": True})

    out = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": tok})

    assert route.call_count == 1 and "hrc_recalculate" not in out.text


async def test_timeout_is_reported_as_uncertain(mock_api):
    mock_api.post("/api/attendance/assignments/batch").mock(side_effect=httpx.ReadTimeout("slow"))
    tok = store_with("assignment_batch", {"employeeIds": ["e1"], "attendanceGroupId": "g1", "effectiveDate": "2026-09-01", "expiryDate": None, "closeExistingManual": True}, {"months": {"open": [], "closed": []}})

    out = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": tok})

    assert out.is_error is True and "不确定" in out.text and "hrc_describe_config" in out.text


async def test_correction_applies_report_recalculation_only_when_numbers_change(mock_api):
    # 纠正由后端自动重算；确认无误、单条撤销确认只改复核状态，数字不变；整批撤销确认对班次不符的天会重算
    mock_api.post("/api/attendance/corrections").mock(
        return_value=httpx.Response(200, json={"id": "c1", "kind": 3, "dateFrom": "2026-08-04", "dateTo": "2026-08-04", "detail": "豁免 旷工"}))
    mock_api.post("/api/attendance/corrections/confirm").mock(
        return_value=httpx.Response(200, json={"confirmedCount": 3, "dates": ["2026-08-04", "2026-08-06", "2026-08-07"]}))
    mock_api.post("/api/attendance/corrections/confirm/revoke").mock(
        return_value=httpx.Response(200, json={"revokedCount": 3, "dates": ["2026-08-04", "2026-08-06", "2026-08-07"]}))
    revoke = mock_api.post("/api/attendance/corrections/c1/revoke")
    fields = {"EmployeeId": "e1", "Kind": 3, "DateFrom": "2026-08-04", "DateTo": "2026-08-04", "Reason": "系统故障导致漏打卡", "ExcusedFlags": 16}
    body = {"employeeId": "e1", "periodCode": "2026-08", "reason": "已核对，确实是忘记打下班卡"}

    async def apply(kind, payload, summary=None):
        out = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": store_with(kind, payload, summary or {})})
        assert out.structured["applied"] is True and "hrc_recalculate" not in out.text, kind
        return out

    assert "已自动重算 2026-08-04 至 2026-08-04" in (await apply("correction_excuse_day", {"fields": fields})).text
    confirmed = await apply("correction_confirm", {"body": body})
    assert "已确认 3 天" in confirmed.text and "重算" not in confirmed.text
    revoked = await apply("correction_confirm_revoke", {"body": body})
    assert "其余数字不变" in revoked.text and "回到待处理" in revoked.text and revoked.structured["result"]["revokedCount"] == 3

    revoke.mock(return_value=httpx.Response(200, json={"id": "c1", "status": 1, "dateFrom": "2026-08-04", "dateTo": "2026-08-04", "detail": "确认无误：缺下班卡"}))
    review_only = await apply("correction_revoke", {"correctionId": "c1", "reason": "确认错了，撤销这次确认"}, {"reviewOnly": True})
    assert "数字不变" in review_only.text and "已自动重算" not in review_only.text
    # 枚举翻成人话，不回显数字
    assert "status=已撤销" in review_only.text and "status=1" not in review_only.text
    revoke.mock(return_value=httpx.Response(200, json={"id": "c1", "status": 1, "dateFrom": "2026-08-04", "dateTo": "2026-08-04", "detail": "豁免当天判定"}))
    real = await apply("correction_revoke", {"correctionId": "c1", "reason": "误操作，需要撤销这条豁免"}, {"reviewOnly": False})
    assert "已自动重算" in real.text


async def test_apply_echo_leaves_out_empty_fields_and_unknown_statuses(mock_api):
    # 新建规则时后端不回 tagName：回显「tagName=None」会让人以为规则没关联上标签
    mock_api.post("/api/attendance/assignment-rules").mock(return_value=httpx.Response(200, json={"id": "r9", "tagName": None, "priority": 0, "effectiveDate": "2026-11-01", "expiryDate": None}))
    tok = store_with("assignment_rule_create", {"tagId": "t1", "attendanceGroupId": "g1", "effectiveDate": "2026-11-01"}, {"months": {"open": [], "closed": []}})
    out = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": tok})
    assert "None" not in out.text and "priority=0" in out.text and "effectiveDate=2026-11-01" in out.text

    mock_api.put("/api/attendance/employee-tags/t1").mock(return_value=httpx.Response(200, json={"id": "t1", "name": "夜班", "status": 1}))
    out = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": store_with("tag_update", {"tagId": "t1", "name": "夜班"}, {"needsRecalculation": False})})
    assert "name=夜班" in out.text and "status" not in out.text.split("③ 依据")[1].split("④")[0]
