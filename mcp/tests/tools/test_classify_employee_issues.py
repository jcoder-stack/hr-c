from datetime import datetime, timezone

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import classify_employee_issues
from .fixtures import BASE, VIEW, mock_employee, mock_period

NOW = datetime(2026, 9, 1, 2, 0, tzinfo=timezone.utc)
ISSUES = {"totalCount": 3, "items": [
    {"employeeId": "e1", "date": "2026-08-04", "issueFlags": 16, "absentMinutes": 90, "lateMinutes": 0, "earlyLeaveMinutes": 0, "makeupDeadlineUtc": "2026-08-11T10:30:00Z", "status": 1, "reviewed": False},
    {"employeeId": "e1", "date": "2026-08-05", "issueFlags": 8, "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0, "makeupDeadlineUtc": "9999-12-31T23:59:59.9999999", "status": 0, "reviewed": False},
    {"employeeId": "e1", "date": "2026-08-10", "issueFlags": 28, "absentMinutes": 480, "lateMinutes": 0, "earlyLeaveMinutes": 0, "makeupDeadlineUtc": "2026-09-03T10:30:00Z", "status": 0, "reviewed": False}]}


@pytest.fixture(autouse=True)
def _fresh_period(mock_api):
    mock_period(mock_api)


def _wire(mock_api, view=VIEW, issues=ISSUES):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=view))
    mock_api.get("/api/attendance/issues").mock(return_value=httpx.Response(200, json=issues))


async def test_four_layers_overview_causes_and_triage(mock_api):
    _wire(mock_api)

    out = await classify_employee_issues.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"}, now=NOW)

    t = out.text
    assert out.is_error is False and "9999" not in t
    assert "这里只按处理方式归类，不分析原因" in t
    s = out.structured
    causes = s["causes"]
    assert causes["missingPunch"]["allOnOneSegment"] is None  # 两个位置都有缺卡，不下「同一段」的结论
    assert [d["date"] for d in causes["late"]["folded"]] == ["2026-08-04"]
    assert causes["warnings"] == {"补卡晚于核算截止，未计入": ["2026-08-04"]}
    assert s["overview"]["issueDays"] == 3
    assert [[d["date"] for d in s["triage"][k]] for k in ("open", "expired", "noDeadline")] == [["2026-08-10"], ["2026-08-04"], ["2026-08-05"]]


async def test_missing_punches_all_on_one_segment_point_at_shift_config(mock_api):
    days = []
    for d in VIEW["days"]:
        if d["date"] == "2026-08-10":
            d = {**d, "segments": [{**VIEW["days"][2]["segments"][0], "checkInLocal": "2026-08-10T08:00:00", "checkOutLocal": "2026-08-10T12:00:00", "flags": 0, "absentMinutes": 0},
                                   {**VIEW["days"][2]["segments"][1]}], "issueFlags": 8, "absentMinutes": 0, "punches": [{"atLocal": "2026-08-10T08:00:00", "source": 0, "kind": 0, "voided": False, "weComMark": 0, "superseded": False}]}
        days.append(d)
    _wire(mock_api, view={**VIEW, "days": days})

    out = await classify_employee_issues.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"}, now=NOW)

    assert out.structured["causes"]["missingPunch"]["allOnOneSegment"] == 2
    assert [d["date"] for d in out.structured["triage"]["configNotMakeup"]] == ["2026-08-05", "2026-08-10"]


async def test_manual_settlement_has_nothing_to_analyze_but_still_warns_when_stale(mock_api):
    # 组刚从人工核算改走而没重算时，汇总行的核算方式也是旧的，提前返回的分支同样要提示
    mock_period(mock_api, configChangedSinceLastRun=True, configChangedAtUtc="2026-08-20T01:00:00Z")
    _wire(mock_api, view={**VIEW, "summary": {**VIEW["summary"], "settlementMode": 1}})

    out = await classify_employee_issues.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"}, now=NOW)

    assert "人工核算" in out.text and "没有异常可分析" in out.text
    assert out.structured["staleNote"] and "可能已过时" in out.text


async def test_presumed_present_settlement_reports_attendance_summary(mock_api):
    _wire(mock_api, view={**VIEW, "summary": {**VIEW["summary"], "settlementMode": 2, "scheduledDays": 23,
                                               "actualWorkDays": 23, "leaveDays": 1}})

    out = await classify_employee_issues.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"}, now=NOW)

    assert out.structured["outcome"] == "presumed_present"
    assert "全勤推定" in out.text
    assert "23" in out.text


async def test_forbidden_issue_list_drops_triage_but_keeps_analysis(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=VIEW))
    mock_api.get("/api/attendance/issues").mock(return_value=httpx.Response(403, json={"error": {"code": None, "message": "forbidden"}}))

    out = await classify_employee_issues.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"}, now=NOW)

    assert out.is_error is False and "补卡时限略" in out.text and "折算为旷工" in out.text


_CONFIRM = {"kind": 4, "status": 0, "detail": "确认无误：缺下班卡", "reason": "核对过打卡原始记录"}
_FIX = {"kind": 0, "status": 0, "detail": "补打卡", "reason": "设备故障"}


def _view_with(**by_date) -> dict:
    return {**VIEW, "days": [{**d, **by_date[d["date"][8:]]} if d["date"][8:] in by_date else d for d in VIEW["days"]]}


async def test_confirmed_and_corrected_days_are_reported_apart(mock_api):
    _wire(mock_api, _view_with(**{"05": {"corrections": [_CONFIRM]}, "10": {"corrections": [_FIX]}}))

    out = await classify_employee_issues.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"}, now=NOW)

    ov = out.structured["overview"]
    assert (ov["correctedDays"], ov["confirmedDays"], ov["reviewedDays"], ov["unreviewedDays"]) == (1, 1, 2, 1)

    issues = {"totalCount": 2, "items": [
        {**ISSUES["items"][0], "reviewed": True, "reviewKind": 1},
        {**ISSUES["items"][1], "reviewed": True, "reviewKind": "Confirmed"}]}
    _wire(mock_api, VIEW, issues)

    triage = await classify_employee_issues.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"}, now=NOW)

    assert [d["date"] for d in triage.structured["triage"]["reviewed"]] == ["2026-08-04"]
    assert [d["date"] for d in triage.structured["triage"]["confirmed"]] == ["2026-08-05"]
