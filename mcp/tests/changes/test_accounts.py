import json

import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import apply_change, preview_change

BASE = "http://host:8080"
PERIODS = {"items": [
    {"code": "2026-08", "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "status": 1, "summarizedAtUtc": None, "summarizedEmployees": 0},
    {"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0}]}


def acc(account="li.si", status=0, **kw):
    return {"account": account, "seenNames": ["李四"], "reason": 0, "status": status, "pendingRowCount": 15, "boundEmployeeId": None, "boundEmployeeName": None,
            "batches": [{"batchId": "b1", "fileName": "punch-0901.xlsx", "kind": "Punch", "rowCount": 12}, {"batchId": "b2", "fileName": "leave.xlsx", "kind": 1, "rowCount": 3}], **kw}


def emp(external=None):
    return {"id": "e1", "name": "李四", "status": 0, "externalIds": external or [], "departments": []}


def mock_common(mock_api, accounts, employee):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json=PERIODS))
    mock_api.get("/api/attendance/wecom-accounts").mock(return_value=httpx.Response(200, json={"items": accounts, "totalCount": len(accounts)}))
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [employee] if employee else [], "totalCount": 1 if employee else 0}))
    preview_change.STORE = PreviewStore()
    apply_change.STORE = preview_change.STORE


async def preview(kind, params):
    return await preview_change.run(HrcApi(BASE), "tok", {"change_kind": kind, "params": params})


async def test_bind_preview_lists_rows_months_and_closed_rows(mock_api):
    mock_common(mock_api, [acc()], emp())
    route = mock_api.get("/api/attendance/wecom-accounts/li.si/bind-preview").mock(return_value=httpx.Response(200, json={
        "employeeName": "李四", "archiveNo": "A001", "employeeCurrentAccount": None, "rowsByKind": {"Punch": 12, "Leave": 1},
        "dataFrom": "2026-08-20T00:00:00", "dataTo": "2026-09-05T00:00:00", "closedRows": 4}))

    out = await preview("account_bind", {"account": "li.si", "employee": "李四"})

    assert route.calls.last.request.headers["authorization"] == "Bearer tok"
    assert "12 行" in out.text and "4 行" in out.text and "已封账" in out.text
    assert out.structured["impact"]["needsRecalculation"] is True and out.structured["impact"]["months"]["open"][0]["code"] == "2026-09"
    assert preview_change.STORE.take(out.structured["previewToken"]).payload == {"account": "li.si", "employeeId": "e1"}

    # 后端的行类型可能是数字字符串
    route.mock(return_value=httpx.Response(200, json={
        "employeeName": "李四", "archiveNo": None, "rowsByKind": {"0": 3}, "dataFrom": "2026-09-01", "dataTo": "2026-09-02", "closedRows": 0}))
    out = await preview("account_bind", {"account": "li.si", "employee": "李四"})
    assert "打卡 3 行" in out.text


async def test_bind_preview_of_ignored_account_warns_and_empty_staging_is_said(mock_api):
    mock_common(mock_api, [acc(status=1)], emp())
    mock_api.get("/api/attendance/wecom-accounts/li.si/bind-preview").mock(return_value=httpx.Response(200, json={
        "employeeName": "李四", "archiveNo": "A1", "rowsByKind": {}, "dataFrom": None, "dataTo": None, "closedRows": 0}))

    out = await preview("account_bind", {"account": "li.si", "employee": "李四"})

    assert out.structured["previewToken"]
    assert out.structured["impact"]["needsRecalculation"] is False


async def test_bind_refusals(mock_api):
    mock_common(mock_api, [acc()], emp([{"provider": 0, "value": "lisi2"}]))
    pv = mock_api.get("/api/attendance/wecom-accounts/li.si/bind-preview").mock(return_value=httpx.Response(200, json={}))
    out = await preview("account_bind", {"account": "li.si", "employee": "李四"})
    assert out.structured["outcome"] == "refused" and "lisi2" in out.text and pv.call_count == 0

    mock_common(mock_api, [acc(status=2, boundEmployeeName="张三")], emp())
    out = await preview("account_bind", {"account": "li.si", "employee": "李四"})
    assert out.structured["outcome"] == "refused" and "张三" in out.text

    mock_common(mock_api, [acc(account="li.si.x")], emp())
    out = await preview("account_bind", {"account": "li.si", "employee": "李四"})
    assert out.structured["outcome"] == "unresolved"


async def test_ignore_preview_and_refusal(mock_api):
    mock_common(mock_api, [acc()], None)
    out = await preview("account_ignore", {"account": "li.si"})
    assert "15 行" in out.text and "punch-0901.xlsx" in out.text and "leave.xlsx" in out.text
    assert out.structured["impact"]["needsRecalculation"] is False and "hrc_recalculate" not in out.text
    assert preview_change.STORE.take(out.structured["previewToken"]).payload == {"account": "li.si"}

    mock_common(mock_api, [acc(status=2, boundEmployeeName="张三")], None)
    out = await preview("account_ignore", {"account": "li.si"})
    assert out.structured["outcome"] == "refused"


async def test_unbind_preview_and_refusal(mock_api):
    mock_common(mock_api, [], emp([{"provider": 0, "value": "li.si", "bindingSource": 1, "matchedName": "李四", "boundAt": "2026-09-20T03:00:00Z"}]))
    out = await preview("account_unbind", {"employee": "li.si"})
    assert "li.si" in out.text and "hrc_recalculate" not in out.text

    mock_common(mock_api, [], emp())
    out = await preview("account_unbind", {"employee": "李四"})
    assert out.structured["outcome"] == "refused"


def store_with(kind, payload, summary):
    store = PreviewStore(); apply_change.STORE = preview_change.STORE = store
    return store.issue(kind, payload, summary)


async def apply(tok):
    return await apply_change.run(HrcApi(BASE), "tok", {"preview_token": tok})


IMPORTS = {"items": [{"id": "b1", "fileName": "punch-0901.xlsx", "kind": 0, "creationTime": "2026-09-01T02:00:00Z"}, {"id": "b2", "fileName": "leave.xlsx", "kind": 1, "creationTime": "2026-09-02T02:00:00Z"}]}
P1, L1 = "punch-0901.xlsx（打卡，2026-09-01 导入）", "leave.xlsx（请假，2026-09-02 导入）"


async def test_apply_bind_reports_counts_batches_and_recalculation(mock_api):
    route = mock_api.post("/api/attendance/wecom-accounts/li.si/bind").mock(return_value=httpx.Response(200, json={"created": 10, "updated": 2, "skippedClosed": 4, "skippedOther": 1, "batchIds": ["b1", "b2"]}))
    mock_api.get("/api/attendance/imports").mock(return_value=httpx.Response(200, json=IMPORTS))
    tok = store_with("account_bind", {"account": "li.si", "employeeId": "e1"}, {"months": {"open": [{"code": "2026-09", "employees": 0, "days": 0}], "closed": ["2026-08"]}})

    out = await apply(tok)

    assert json.loads(route.calls.last.request.content) == {"employeeId": "e1"}
    assert out.structured["applied"] is True and out.structured["result"]["batchNames"] == [P1, L1]
    assert "hrc_recalculate" in out.text and "2026-09" in out.text

    # 补入的行都不在未封账月份：不提重算
    route.mock(return_value=httpx.Response(200, json={"created": 3, "updated": 0, "skippedClosed": 0, "skippedOther": 0, "batchIds": []}))
    out = await apply(store_with("account_bind", {"account": "li.si", "employeeId": "e1"}, {"months": {"open": [], "closed": ["2026-08"]}}))
    assert "hrc_recalculate" not in out.text


async def test_apply_unbind_lists_batches_and_rollback_hint(mock_api):
    route = mock_api.post("/api/attendance/wecom-accounts/by-employee/e1/unbind").mock(return_value=httpx.Response(200, json={"account": "li.si", "affectedBatchIds": ["b1"]}))
    mock_api.get("/api/attendance/imports").mock(return_value=httpx.Response(200, json=IMPORTS))
    out = await apply(store_with("account_unbind", {"employeeId": "e1"}, {"needsRecalculation": False}))

    assert route.call_count == 1 and out.structured["result"]["batchNames"] == [P1]


async def test_apply_falls_back_to_ids_when_imports_forbidden(mock_api):
    mock_api.post("/api/attendance/wecom-accounts/by-employee/e1/unbind").mock(return_value=httpx.Response(200, json={"account": "li.si", "affectedBatchIds": ["b1"]}))
    mock_api.get("/api/attendance/imports").mock(return_value=httpx.Response(403, json={"error": {"message": "no"}}))
    out = await apply(store_with("account_unbind", {"employeeId": "e1"}, {}))

    assert out.structured["applied"] is True and "b1" in out.text


async def test_apply_ignore_returns_empty_result(mock_api):
    route = mock_api.post("/api/attendance/wecom-accounts/li.si/ignore").mock(return_value=httpx.Response(204))
    out = await apply(store_with("account_ignore", {"account": "li.si"}, {}))
    assert route.call_count == 1 and out.structured["applied"] is True and out.structured["result"] == {"batchNames": []}
    assert "hrc_recalculate" not in out.text


async def test_apply_timeout_on_account_kind_points_to_account_tools(mock_api):
    mock_api.post("/api/attendance/wecom-accounts/li.si/bind").mock(side_effect=httpx.ConnectTimeout("slow"))
    out = await apply(store_with("account_bind", {"account": "li.si", "employeeId": "e1"}, {}))

    assert out.is_error is True and out.structured["outcome"] == "uncertain"
    assert "hrc_list_unbound_accounts" in out.text and "hrc_describe_config" not in out.text
