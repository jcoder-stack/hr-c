from datetime import date

import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.evidence import _NO_VERDICT_WORDS
from hrc_mcp.tools import anomaly_history
from ..schema_check import assert_matches_output_schema
from .fixtures import BASE

PERIODS = [{"code": f"2026-{m:02d}", "dateFrom": f"2026-{m:02d}-01", "dateTo": f"2026-{m:02d}-28", "status": 1 if m < 9 else 0} for m in (6, 7, 8, 9)]


def summary(eid: str, issue: int, *, absent: int = 0, late: int = 0, account: str | None = "", group: str = "组一") -> dict:
    return {"employeeId": eid, "employeeName": f"姓名{eid}", "weComAccount": f"acc_{eid}" if account == "" else account, "departmentName": "公司/生产部",
            "attendanceGroupName": group, "issueDays": issue, "unreviewedDays": issue, "absentDays": absent, "lateDays": late,
            "earlyLeaveDays": 0, "missingCheckInDays": 0, "missingCheckOutDays": 0}


def employee(eid: str, hire: str | None = None, leave: str | None = None) -> dict:
    return {"id": eid, "name": f"姓名{eid}", "employments": [{"hireDate": hire, "leaveDate": leave}]}


def _mock(mock_api, by_period: dict[str, list[dict]], *, employees: list[dict], failing: set[str] = frozenset(), employees_status: int = 200,
          views: dict[str, dict | int] | None = None):
    """views：周期编码 → 周期视图里要加的字段，或整数状态码表示取失败；没给的期是没有提示的视图。"""
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS}))
    for p in PERIODS:
        view = (views or {}).get(p["code"], {})
        mock_api.get(f"/api/attendance/periods/{p['code']}").mock(return_value=httpx.Response(200, json={**p, **view}) if isinstance(view, dict)
                                                                  else httpx.Response(view, json={"error": {"code": "Attendance:010399", "message": "周期服务暂时不可用"}}))

    def handler(request):
        code = request.url.params["From"][:7]
        if code in failing:
            return httpx.Response(500, json={"error": {"code": "Attendance:010399", "message": "异常服务暂时不可用"}})
        rows = by_period.get(code, [])
        skip, size = int(request.url.params["SkipCount"]), int(request.url.params["MaxResultCount"])
        return httpx.Response(200, json={"items": rows[skip:skip + size], "totalCount": len(rows)})
    route = mock_api.get("/api/attendance/issues/by-employee").mock(side_effect=handler)
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(
        employees_status, json={"items": employees, "totalCount": len(employees)} if employees_status == 200 else {}))
    return route


async def _run(today=date(2026, 10, 5), **arguments):
    return await anomaly_history.run(HrcApi(BASE), "tok", {"period": "2026-09", "count": 3, **arguments}, today=today)


async def test_people_ranked_by_periods_with_issues_and_not_employed_periods_marked(mock_api):
    # 甲三期都旷工；乙只有 9 月一次但天数多；丙 8 月才入职、两期都迟到
    _mock(mock_api, {"2026-07": [summary("a", 2, absent=2)], "2026-08": [summary("a", 3, absent=3), summary("c", 1, late=1)],
                     "2026-09": [summary("a", 2, absent=2), summary("b", 9, absent=9), summary("c", 2, late=2)]},
          employees=[employee("a"), employee("b"), employee("c", "2026-08-10")])
    out = await _run()
    people = out.structured["people"]
    assert out.structured["periods"] == ["2026-07", "2026-08", "2026-09"]
    assert [(p["account"], p["periodsWithIssues"], p["totalIssueDays"]) for p in people] == [("acc_a", 3, 7), ("acc_c", 2, 3), ("acc_b", 1, 9)]
    # 没在职的期是 None，在职但没异常的期是 0
    assert people[1]["byPeriod"]["2026-07"] is None
    assert people[2]["byPeriod"]["2026-07"]["issueDays"] == 0
    assert "2026-07 不在职" in out.text
    assert not [w for w in _NO_VERDICT_WORDS if w in out.text]
    assert_matches_output_schema(anomaly_history.SPEC, out)


async def test_count_is_required_and_never_defaulted(mock_api):
    out = await anomaly_history.run(HrcApi(BASE), "tok", {"period": "2026-09"})
    assert out.is_error and "看几个周期请 HR 说" in out.text


async def test_fewer_periods_than_asked_are_said(mock_api):
    _mock(mock_api, {"2026-06": [summary("a", 1, absent=1)]}, employees=[employee("a")])
    out = await _run(count=6)
    assert out.structured["periods"] == ["2026-06", "2026-07", "2026-08", "2026-09"]
    assert "4 个周期" in out.text


async def test_pages_through_every_person(mock_api, monkeypatch):
    monkeypatch.setattr(anomaly_history, "_PAGE", 2)
    _mock(mock_api, {"2026-09": [summary(f"p{i}", 1) for i in range(5)]}, employees=[])
    out = await _run()
    assert len(out.structured["people"]) == 5


async def test_one_period_failing_keeps_the_others_and_is_named(mock_api):
    # 没绑账号的人只按姓名称呼
    _mock(mock_api, {"2026-09": [summary("a", 1, absent=1, account=None)]}, employees=[employee("a")], failing={"2026-08"})
    out = await _run()
    assert out.structured["unavailable"] == {"2026-08": "异常服务暂时不可用"}
    person = out.structured["people"][0]
    assert "2026-08" not in person["byPeriod"]
    assert (person["name"], person["account"]) == ("姓名a", None)
    assert "2026-08没取到" in out.text and "Attendance:" not in out.text
    assert_matches_output_schema(anomaly_history.SPEC, out)


async def test_without_employment_records_quiet_periods_count_as_zero(mock_api):
    _mock(mock_api, {"2026-09": [summary("a", 1, absent=1)]}, employees=[], employees_status=500)
    out = await _run()
    assert out.structured["people"][0]["byPeriod"]["2026-07"]["issueDays"] == 0
    assert "任职记录没取到" in out.text


async def test_one_person_without_issues_says_so(mock_api):
    _mock(mock_api, {"2026-09": [summary("b", 1)]}, employees=[_person("a")])
    out = await _run(employee="acc_a")
    assert out.structured["people"] == []
    assert "都没有异常" in out.text


async def test_history_marks_stale_period(mock_api):
    skipped_leave = {"importCoverage": [
        {"kind": "Leave", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-28", "lastBatchId": "b2", "skippedNotInRoster": 5}]}
    _mock(mock_api, {"2026-07": [summary("a", 2, absent=2)], "2026-08": [summary("a", 1, late=1)], "2026-09": [summary("a", 3, absent=3)]},
          employees=[employee("a")],
          views={"2026-07": {"status": 0, "configChangedSinceLastRun": True, "configChangedAtUtc": "2026-08-05T03:00:00Z"}, "2026-08": skipped_leave, "2026-09": 500})
    out = await _run()
    pc = out.structured["periodCompleteness"]
    assert pc["2026-07"] == {"stale": True, "inProgress": False, "importHints": []}
    assert pc["2026-08"] == {"stale": False, "inProgress": False, "importHints": ["请假 5 行因账号未关联员工被跳过"]}
    assert pc["2026-09"] == {"stale": None, "inProgress": None, "importHints": None}
    assert "（数字可能已过时）" in out.text
    # 导入提示每期在文末写一次，不随每个人重复
    assert out.text.count("因账号未关联员工被跳过") == 1
    assert "数据齐备度没取到" in out.text
    # 齐备度取失败不算这一期的异常没取到
    assert out.structured["unavailable"] == {}
    assert_matches_output_schema(anomaly_history.SPEC, out)


def _person(eid: str) -> dict:
    return {**employee(eid), "status": 0, "externalIds": [{"provider": 0, "value": f"acc_{eid}"}], "departments": []}


_STALE = {"status": 0, "configChangedSinceLastRun": True, "configChangedAtUtc": "2026-08-05T03:00:00Z"}


def _conclusion(out) -> str:
    return out.text.split("\n")[1]


async def test_history_single_person_conclusion_lists_every_period(mock_api):
    _mock(mock_api, {"2026-07": [summary("a", 2, absent=2), summary("b", 1, late=1)], "2026-09": [summary("a", 3, late=3), summary("b", 4, late=4)]},
          employees=[_person("a")], views={"2026-07": _STALE})
    out = await _run(employee="acc_a")
    assert out.structured["people"][0]["periodsWithIssues"] == 2 and len(out.structured["people"]) == 1
    conclusion = _conclusion(out)
    assert "3 期里 2 期有异常" in conclusion
    assert "2026-07 2 天" in conclusion and "2026-08" in conclusion and "2026-09 3 天" in conclusion and "可能已过时" in conclusion
    assert_matches_output_schema(anomaly_history.SPEC, out)


async def test_history_single_person_quiet_but_not_employed_lists_periods(mock_api):
    me = {**_person("a"), "employments": [{"hireDate": "2026-08-10", "leaveDate": None}]}
    _mock(mock_api, {"2026-09": [summary("b", 1)]}, employees=[me])
    out = await _run(employee="acc_a")
    conclusion = _conclusion(out)
    assert out.structured["people"] == []
    assert "在职的 2 期" in conclusion and "这 3 期都没有异常" not in conclusion
    assert "2026-07 不在职" in conclusion
