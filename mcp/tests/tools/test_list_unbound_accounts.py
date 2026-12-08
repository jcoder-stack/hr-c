import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import list_unbound_accounts

BASE = "http://host:8080"
URL = "/api/attendance/wecom-accounts"


def _item(account: str, **over) -> dict:
    base = {"account": account, "seenNames": ["张三"], "firstSeen": "2026-06-01", "lastSeen": "2026-09-20", "reason": 0, "status": 0,
            "pendingRowCount": 12, "boundEmployeeId": None, "boundEmployeeName": None,
            "batches": [{"batchId": "b1", "fileName": "6月打卡.xlsx", "kind": 0, "rowCount": 10},
                        {"batchId": "b2", "fileName": "6月请假.xlsx", "kind": "Leave", "rowCount": 2}]}
    base.update(over)
    return base


async def test_lists_pending_accounts_with_reason_batches_and_remainder(mock_api):
    route = mock_api.get(URL).mock(return_value=httpx.Response(200, json={"totalCount": 51, "items": [_item("zhangsan")]}))

    out = await list_unbound_accounts.run(HrcApi(BASE), "tok", {})

    assert route.calls.last.request.url.params["Status"] == "0"
    # 没列全时说还剩几个
    assert "还有 50 个" in out.text
    s = out.structured
    assert s["outcome"] == "found" and s["returned"] == 1
    assert s["accounts"][0]["reason"] == "花名册无此姓名" and s["accounts"][0]["batches"][1]["kind"] == "请假"
    assert "Attendance:" not in out.text


async def test_all_status_omits_status_param(mock_api):
    route = mock_api.get(URL).mock(return_value=httpx.Response(200, json={"totalCount": 1, "items": [_item("wangwu", status=2, boundEmployeeName="王五")]}))

    out = await list_unbound_accounts.run(HrcApi(BASE), "tok", {"status": "全部", "filter": "wang"})

    params = route.calls.last.request.url.params
    assert "Status" not in params and params["Filter"] == "wang"
    assert "已绑定 王五" in out.text


async def test_empty_result_is_stated(mock_api):
    mock_api.get(URL).mock(return_value=httpx.Response(200, json={"totalCount": 0, "items": []}))

    out = await list_unbound_accounts.run(HrcApi(BASE), "tok", {})

    assert "没有待处理的账号" in out.text and out.structured["outcome"] == "none"
