import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import pending_requests
from .fixtures import BASE
from ..schema_check import assert_matches_output_schema

CODE = "2026-10"
_KINDS = ("leave", "outing", "business-trip", "makeup")


def _leave(account: str, date: str, **extra) -> dict:
    return {"id": f"l-{account}-{date}", "employeeId": f"id-{account}", "employeeName": "姓名不该出现", "weComAccount": account, "status": 2,
            "leaveType": 0, "dateFrom": f"{date}T00:00:00", "dateTo": f"{date}T00:00:00", "statedText": "1天", "reason": "家里有事", **extra}


def _makeup(account: str, date: str) -> dict:
    return {"id": f"m-{account}-{date}", "employeeId": f"id-{account}", "employeeName": "姓名不该出现", "weComAccount": account, "status": 2,
            "date": f"{date}T00:00:00", "punchTimeUtc": f"{date}T01:00:00Z", "approvalComment": "等待部门长审批"}


def _page(items: list[dict]) -> httpx.Response:
    return httpx.Response(200, json={"totalCount": len(items), "items": items})


def _mock(mock_api, **by_kind):
    mock_api.get(f"/api/attendance/periods/{CODE}").mock(
        return_value=httpx.Response(200, json={"code": CODE, "dateFrom": "2026-10-01T00:00:00", "dateTo": "2026-10-31T00:00:00"}))
    return {k: mock_api.get(f"/api/attendance/{k}-requests").mock(return_value=_page(by_kind.get(k.replace("-", "_"), []))) for k in _KINDS}


async def _run(**arguments):
    return await pending_requests.run(HrcApi(BASE), "tok", {"period": CODE, **arguments})


async def test_only_pending_requests_in_the_period_are_asked_for(mock_api):
    routes = _mock(mock_api)

    await _run()

    for route in routes.values():
        params = route.calls.last.request.url.params
        assert (params["Status"], params["From"], params["To"]) == ("2", "2026-10-01", "2026-10-31")


async def test_groups_by_account_and_counts_people_once_across_kinds(mock_api):
    _mock(mock_api, leave=[_leave("zhangsan", "2026-10-03"), _leave("zhangsan", "2026-10-05")],
          makeup=[_makeup("lisi", "2026-10-02"), _makeup("zhangsan", "2026-10-09")])

    out = await _run()

    assert out.is_error is False
    assert out.structured["personCount"] == 2 and out.structured["requestCount"] == 4
    assert out.structured["byKind"] == {"请假": 2, "补卡": 2}
    assert [p["account"] for p in out.structured["people"]] == ["lisi", "zhangsan"]
    assert "姓名不该出现" not in out.text and "等待部门长审批" in out.text
    assert_matches_output_schema(pending_requests.SPEC, out)


async def test_kinds_limits_which_endpoints_are_called(mock_api):
    routes = _mock(mock_api, makeup=[_makeup("lisi", "2026-10-02")])

    out = await _run(kinds=["补卡"])

    assert routes["makeup"].called and not routes["leave"].called and not routes["outing"].called
    assert out.structured["byKind"] == {"补卡": 1}


async def test_nothing_pending_says_so(mock_api):
    _mock(mock_api)

    out = await _run()

    assert out.is_error is False and out.structured["outcome"] == "none" and out.structured["personCount"] == 0
    assert "没有审批中的假勤" in out.text


async def test_forbidden_and_missing_period_are_tool_errors_without_codes(mock_api):
    mock_api.get(f"/api/attendance/periods/{CODE}").mock(return_value=httpx.Response(404, json={"error": {"code": "Attendance:010301", "message": "不存在"}}))
    missing = await _run()

    mock_api.get(f"/api/attendance/periods/{CODE}").mock(
        return_value=httpx.Response(200, json={"code": CODE, "dateFrom": "2026-10-01T00:00:00", "dateTo": "2026-10-31T00:00:00"}))
    mock_api.get("/api/attendance/leave-requests").mock(return_value=httpx.Response(403, json={"error": {"message": "no"}}))
    forbidden = await _run(kinds="请假")

    for out in (missing, forbidden):
        assert out.is_error is True and "Attendance:" not in out.text
    assert missing.structured["outcome"] == "no_period" and forbidden.structured["outcome"] == "forbidden"
