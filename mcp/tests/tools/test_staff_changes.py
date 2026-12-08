from datetime import date

import httpx
import pytest

from hrc_mcp.backend import HrcApi, Unauthorized
from hrc_mcp.tools import staff_changes
from .fixtures import BASE

PERIOD = {"code": "2026-09", "dateFrom": "2026-08-26", "dateTo": "2026-09-25", "status": 0}
NEXT = {"code": "2026-10", "dateFrom": "2026-09-26", "dateTo": "2026-10-25", "status": 0}


def _emp(eid: str, account: str | None, spans: list[tuple[str, str | None]], dept: str = "研发中心/平台组") -> dict:
    return {"id": eid, "name": f"姓名{eid}", "externalIds": [{"provider": 0, "value": account}] if account else [],
            "departments": [{"path": ["公司", *dept.split("/")]}], "employments": [{"hireDate": h, "leaveDate": l} for h, l in spans]}


def _mock(mock_api, employees: list[dict], setup: list[dict] | None = None, setup_status: int = 200, periods: list[dict] | None = None):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": periods if periods is not None else [PERIOD]}))
    mock_api.get(f"/api/attendance/periods/{PERIOD['code']}").mock(return_value=httpx.Response(200, json=PERIOD))
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": employees, "totalCount": len(employees)}))
    body = {"items": setup or []} if setup_status == 200 else {"error": {"code": "Attendance:010399", "message": "后端暂时不可用"}}
    mock_api.get(f"/api/attendance/periods/{PERIOD['code']}/setup-issues").mock(return_value=httpx.Response(setup_status, json=body))


AFTER_PERIOD = date(2026, 10, 5)


async def _run(today: date = AFTER_PERIOD):
    return await staff_changes.run(HrcApi(BASE), "tok", {"period": "2026-09"}, today=today)


async def test_boundary_days_count_and_neighbours_do_not(mock_api):
    _mock(mock_api, [_emp("a", "in_first", [("2026-08-26", None)]), _emp("b", "before", [("2026-08-25", None)]),
                     _emp("c", "out_last", [("2020-01-01", "2026-09-25")]), _emp("d", "after", [("2020-01-01", "2026-09-26")])])
    out = await _run()
    assert [r["account"] for r in out.structured["joined"]] == ["in_first"]
    assert [r["account"] for r in out.structured["left"]] == ["out_last"]
    assert out.structured["dateFrom"] == "2026-08-26" and out.structured["dateTo"] == "2026-09-25"


async def test_rehired_person_appears_on_both_lists(mock_api):
    _mock(mock_api, [_emp("a", "back", [("2020-01-01", "2026-08-30"), ("2026-09-10", None)])])
    out = await _run()
    assert [r["date"] for r in out.structured["left"]] == ["2026-08-30"]
    assert [r["date"] for r in out.structured["joined"]] == ["2026-09-10"]


async def test_status_marks_counts_and_ordering(mock_api):
    _mock(mock_api, [_emp("a", "done", [("2026-08-27", None)]), _emp("b", None, [("2026-09-02", None)]),
                     _emp("c", "grpless", [("2026-09-05", None)]), _emp("g", "gappy", [("2026-09-01", None)]),
                     _emp("d", "punchy", [("2020-01-01", "2026-09-03")]), _emp("e", "clean", [("2020-01-01", "2026-08-28")])],
          [{"type": 0, "employeeId": "c"}, {"type": "NoAssignment", "employeeId": "b"}, {"type": "AssignmentGap", "employeeId": "g", "missingDays": 5},
           {"type": 12, "employeeId": "d"}, {"type": 3, "employeeId": "a"}])
    out = await _run()
    joined, left = out.structured["joined"], out.structured["left"]
    # 未处理的排前（未分组或未绑账号），再按日期；分配有空档也算未分组
    assert [r["account"] for r in joined] == ["gappy", "姓名b", "grpless", "done"]
    assert [(r["grouped"], r["bound"], r["daysWithoutGroup"]) for r in joined] == [
        (False, True, 5), (False, False, None), (False, True, None), (True, True, None)]
    assert [(r["account"], r["punchesAfterLeaving"]) for r in left] == [("punchy", True), ("clean", False)]
    assert out.structured["statusUnavailable"] is False
    assert out.structured["nextPeriod"] is None and all(r.get("nextPeriodCheck") is None for r in left)


async def test_setup_issue_failure_keeps_lists_and_says_so(mock_api):
    _mock(mock_api, [_emp("a", "newbie", [("2026-09-01", None)]), _emp("b", "gone", [("2020-01-01", "2026-09-02")])], setup_status=500)
    out = await _run()
    assert out.structured["statusUnavailable"] is True and not out.is_error
    assert out.structured["joined"][0]["grouped"] is None and out.structured["left"][0]["punchesAfterLeaving"] is None
    assert "没取到" in out.text
    assert "Attendance:" not in out.text


async def test_empty_period_says_so(mock_api):
    _mock(mock_api, [_emp("a", "old", [("2020-01-01", None)])])
    out = await _run()
    assert out.structured["joined"] == [] and out.structured["left"] == [] and not out.is_error


async def test_unknown_period_is_a_plain_error(mock_api):
    mock_api.get("/api/attendance/periods/2099-01").mock(return_value=httpx.Response(404, json={"error": {"code": "Attendance:010301", "message": "x"}}))
    out = await staff_changes.run(HrcApi(BASE), "tok", {"period": "2099-01"})
    assert out.is_error and "2099-01" in out.text and "Attendance:" not in out.text


async def test_period_permission_denied_is_said_plainly(mock_api):
    mock_api.get("/api/attendance/periods/2026-09").mock(return_value=httpx.Response(403, json={"error": {"code": "Volo.Authorization:010001", "message": "x"}}))
    out = await _run()
    assert out.is_error and "没有查看周期的权限" in out.text and "没有找到周期" not in out.text and "Attendance:" not in out.text


async def test_expired_token_is_not_turned_into_an_unknown_period(mock_api):
    mock_api.get("/api/attendance/periods/2026-09").mock(return_value=httpx.Response(401))
    with pytest.raises(Unauthorized):
        await _run()


LEAVER = [_emp("d", "gone", [("2020-01-01", "2026-09-03")])]


def _mock_next(mock_api, coverage: list[dict], setup: list[dict] | None = None, setup_status: int = 200):
    mock_api.get("/api/attendance/periods/2026-10").mock(return_value=httpx.Response(200, json={**NEXT, "importCoverage": coverage}))
    body = {"items": setup or []} if setup_status == 200 else {"error": {"code": "Attendance:010399", "message": "x"}}
    return mock_api.get("/api/attendance/periods/2026-10/setup-issues").mock(return_value=httpx.Response(setup_status, json=body))


_IMPORTED = [{"kind": 0, "coveredFrom": "2026-09-26", "coveredThrough": "2026-10-03", "lastBatchId": "b1"}]


async def test_leaver_checked_against_the_imported_next_period(mock_api):
    _mock(mock_api, LEAVER, periods=[PERIOD, NEXT])
    _mock_next(mock_api, _IMPORTED, [{"type": 12, "employeeId": "d"}])
    out = await _run()
    row = out.structured["left"][0]
    assert row["punchesAfterLeaving"] is True and row["nextPeriodCheck"] == "punches" and out.structured["nextPeriod"] == "2026-10"

    # 下个周期已导入打卡、离职后没有打卡：已核对
    _mock_next(mock_api, _IMPORTED)
    out = await _run()
    assert out.structured["left"][0]["nextPeriodCheck"] == "clean" and out.structured["left"][0]["punchesAfterLeaving"] is False


async def test_next_period_failure_is_noted_without_error_codes(mock_api):
    _mock(mock_api, LEAVER, periods=[PERIOD, NEXT])
    _mock_next(mock_api, _IMPORTED, setup_status=500)
    out = await _run()
    assert out.structured["left"][0]["nextPeriodCheck"] == "unavailable" and not out.is_error
    assert "Attendance:" not in out.text

    # 周期列表本身没取到：同样是未核对，不是出错
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(500, json={"error": {"code": "Attendance:010399", "message": "x"}}))
    out = await _run()
    assert out.structured["left"][0]["nextPeriodCheck"] == "unavailable" and not out.is_error
    assert "Attendance:" not in out.text


async def test_next_period_not_started_is_not_checked(mock_api):
    _mock(mock_api, LEAVER, periods=[PERIOD, NEXT])
    detail = mock_api.get("/api/attendance/periods/2026-10").mock(return_value=httpx.Response(200, json=NEXT))
    setup = mock_api.get("/api/attendance/periods/2026-10/setup-issues").mock(return_value=httpx.Response(200, json={"items": []}))
    out = await _run(today=date(2026, 9, 20))
    row = out.structured["left"][0]
    assert row["nextPeriodCheck"] == "not_started" and row["punchesAfterLeaving"] is False
    assert not detail.called and not setup.called


async def test_next_period_without_imported_punches_cannot_confirm(mock_api):
    # 两个周期都在真实今天之后：只有按注入的 today 判断，下个周期才算已开始、打卡才算没导
    far, far_next = {**PERIOD, "dateFrom": "2998-12-26", "dateTo": "2999-01-25"}, {**NEXT, "dateFrom": "2999-01-26", "dateTo": "2999-02-25"}
    _mock(mock_api, [_emp("d", "gone", [("2020-01-01", "2999-01-10")])], periods=[far, far_next])
    mock_api.get(f"/api/attendance/periods/{PERIOD['code']}").mock(return_value=httpx.Response(200, json=far))
    mock_api.get("/api/attendance/periods/2026-10").mock(return_value=httpx.Response(200, json={**far_next, "importCoverage": [{"kind": 0, "lastBatchId": None}]}))
    setup = mock_api.get("/api/attendance/periods/2026-10/setup-issues").mock(return_value=httpx.Response(200, json={"items": []}))

    out = await _run(today=date(2999, 2, 5))

    row = out.structured["left"][0]
    assert row["nextPeriodCheck"] == "not_imported" and row["punchesAfterLeaving"] is False and not setup.called
