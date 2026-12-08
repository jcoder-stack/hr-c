import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import employee_period
from .fixtures import BASE, VIEW, mock_employee, mock_period


@pytest.fixture(autouse=True)
def _fresh_period(mock_api):
    mock_period(mock_api)


async def test_only_notable_days_are_listed(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=VIEW))

    out = await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"})

    assert out.is_error is False
    s = out.structured
    assert s["outcome"] == "ok" and s["summary"]["actualWorkDays"] == 18.5 and [d["date"] for d in s["notableDays"]] == ["2026-08-04", "2026-08-05", "2026-08-07", "2026-08-10", "2026-08-12"]


@pytest.mark.parametrize("pending,expected", [(16, True), (0, False)])
async def test_summary_line_shows_pending_shift_mismatch_only_when_present(mock_api, pending, expected):
    mock_employee(mock_api)
    view = {**VIEW, "summary": {**VIEW["summary"], "shiftMismatchPendingDays": pending}}
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=view))

    out = await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"})

    assert ("、班次不符待处理 16 天" in out.text) is expected


async def test_manual_settlement_shows_words_not_zeros(mock_api):
    mock_employee(mock_api)
    view = {**VIEW, "summary": {**VIEW["summary"], "settlementMode": "Manual", "actualWorkDays": 0, "scheduledDays": 0}}
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=view))

    out = await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"})

    assert "人工核算" in out.text and "应出勤 0 天" not in out.text and out.structured["summary"]["settlementMode"] == "人工核算"


async def test_whole_month_without_punches_points_at_hire_and_leave_dates(mock_api):
    mock_employee(mock_api)
    days = [{**d, "punches": [], "requestDetails": [], "requests": []} for d in VIEW["days"]]
    view = {**VIEW, "days": days, "employment": {"hireDate": None, "leaveDate": None, "status": 0}}
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=view))

    out = await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"})

    assert "整月没有任何打卡" in out.text and "入职（未登记）" in out.text and "离职（未登记）" in out.text


async def test_setup_issues_are_read_for_this_person_only(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=VIEW))
    route = mock_api.get("/api/attendance/periods/2026-08/setup-issues").mock(
        return_value=httpx.Response(200, json={"items": [{"type": 0}]}))
    out = await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"})
    assert route.calls.last.request.url.params["EmployeeId"] == "e1"
    assert "配置问题" in out.text
    assert out.structured["setupIssues"] == [{"type": 0}]


async def test_unknown_person_stops(mock_api):
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))

    out = await employee_period.run(HrcApi(BASE), "tok", {"employee": "nobody", "period": "2026-08"})

    assert out.is_error is True and "没有找到" in out.text


async def _period_with(mock_api, **workbench):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=VIEW))
    mock_period(mock_api, **workbench)
    return await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"})


async def test_stale_note_in_tenant_time_and_never_for_unreadable_or_closed_periods(mock_api):
    stale = await _period_with(mock_api, configChangedSinceLastRun=True, configChangedAtUtc="2026-09-30T16:05:00Z")
    closed = await _period_with(mock_api, status=1, configChangedSinceLastRun=True, configChangedAtUtc="2026-09-30T16:05:00Z")
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(403, json={"error": {"code": None, "message": "forbidden"}}))
    unreadable = await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"})

    assert stale.structured["staleNote"] and stale.structured["staleNote"] in stale.text
    assert "10-01 00:05" in stale.text and "UTC" not in stale.text
    assert closed.structured["staleNote"] is None and "可能已过时" not in closed.text
    assert unreadable.is_error is False and unreadable.structured["staleNote"] is None


async def test_confirmed_day_is_marked_but_figures_stay_listed(mock_api):
    mock_employee(mock_api)
    confirm = {"kind": 4, "status": 0, "detail": "确认无误：缺下班卡", "reason": "核对过打卡原始记录"}
    days = [{**d, "corrections": [confirm]} if d["date"] == "2026-08-05" else d for d in VIEW["days"]]
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json={**VIEW, "days": days}))

    out = await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"})

    entries = {e["date"]: e for e in out.structured["notableDays"]}
    assert (entries["2026-08-05"]["confirmed"], entries["2026-08-05"]["corrected"]) == (True, False)
    assert entries["2026-08-12"]["corrected"] is True and entries["2026-08-12"]["confirmed"] is False


async def test_overtime_hours_are_read_out_from_minutes_and_left_out_when_none(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=VIEW))

    out = await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"})

    assert "加班 10 小时" in out.text and out.structured["summary"]["overtimeHours"] == 10

    none = {**VIEW, "summary": {**VIEW["summary"], "overtimeMinutes": 0}}
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=none))
    out = await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08"})
    assert "加班" not in out.text
