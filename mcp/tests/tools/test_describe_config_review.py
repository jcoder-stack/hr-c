import re

import httpx
import pytest

from hrc_mcp.backend import HrcApi, Unauthorized
from hrc_mcp.tools import describe_config
from hrc_mcp.tools.describe import common as describe_common

BASE = "http://host:8080"
GROUPS = [
    {"id": "g1", "code": "G1", "name": "标准考勤", "isActive": True, "holidayCalendarCode": None},
    {"id": "g2", "code": "G2", "name": "夜班考勤", "isActive": True, "holidayCalendarCode": "NIGHT"},
    {"id": "g3", "code": "G3", "name": "旧考勤", "isActive": False, "holidayCalendarCode": "NIGHT"},
]
SETTINGS = {"defaultAttendanceGroupId": "g1", "periodStartDay": 26, "standardWorkdayMinutes": 480, "halfDaySplitTime": "12:00:00",
            "makeupAcceptanceDays": 3, "requestAcceptanceDays": None, "scheduleHorizonMonths": 3,
            "scheduleHorizonAutoRoll": True, "scheduleWindowToleranceHours": 4, "hrRosterRootDepartment": None, "exemptHireDate": True}


def _run(what, **extra):
    return describe_config.run(HrcApi(BASE), "tok", {"what": what, **extra})


def _groups(mock_api, status=200):
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(status, json={"items": GROUPS, "totalCount": len(GROUPS)}))


def _settings(mock_api, **override):
    mock_api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json={**SETTINGS, **override}))


def _value(text: str, field: str) -> str:
    """依据段里某项设置的取值（字段名后「：」之后的部分）。"""
    return re.search(rf"- {re.escape(field)}[^：\n]*：(.*)", text).group(1)


async def test_settings_name_the_default_group_and_report_values_as_stored(mock_api):
    _groups(mock_api)
    _settings(mock_api)

    out = await _run("settings")

    s = out.structured["settings"]
    assert out.structured["what"] == "settings" and not out.is_error
    assert s["defaultAttendanceGroup"] == "标准考勤" and s["periodStartDay"] == 26 and s["standardWorkdayMinutes"] == 480
    assert s["halfDaySplitTime"] == "12:00:00" and s["makeupAcceptanceDays"] == 3 and s["exemptHireDate"] is True


async def test_unset_settings_say_unset_and_what_that_means(mock_api):
    _groups(mock_api)
    _settings(mock_api, defaultAttendanceGroupId=None, makeupAcceptanceDays=None, hrRosterRootDepartment="")

    out = await _run("settings")

    s = out.structured["settings"]
    assert s["defaultAttendanceGroup"] is None and s["requestAcceptanceDays"] is None and s["makeupAcceptanceDays"] is None
    for field in ("默认考勤组", "上月补卡的核算截止", "上月请假、外出、出差的核算截止", "花名册根部门"):
        assert _value(out.text, field).startswith("未设"), field
    assert "当天没有排班" in _value(out.text, "默认考勤组")


async def test_zero_acceptance_days_is_a_value_not_unset(mock_api):
    _groups(mock_api)
    _settings(mock_api, makeupAcceptanceDays=0)

    out = await _run("settings")

    assert out.structured["settings"]["makeupAcceptanceDays"] == 0
    assert not _value(out.text, "上月补卡的核算截止").startswith("未设")


async def test_settings_survive_an_unreadable_group_list(mock_api):
    _groups(mock_api, status=403)
    _settings(mock_api)

    out = await _run("settings")

    assert not out.is_error and out.structured["settings"]["defaultAttendanceGroup"] is None
    assert "读不到它的名字" in out.text


def _cal(code, year, name, entries, *, active=True, default=False):
    return {"id": f"{code}-{year}", "code": code, "year": year, "name": name, "isActive": active, "isDefault": default,
            "entries": [{"date": f"{year}-01-0{i + 1}", "type": 0} for i in range(entries)], "exclusions": []}


def _calendars(mock_api, rows):
    return mock_api.get("/api/attendance/holiday-calendars").mock(return_value=httpx.Response(200, json={"items": rows, "totalCount": len(rows)}))


async def test_calendars_merge_by_code_with_year_entry_counts_and_users(mock_api, monkeypatch):
    monkeypatch.setattr(describe_common, "today", lambda: "2026-10-05")
    stopped = {"id": "g4", "code": "G4", "name": "停掉的组", "isActive": False, "holidayCalendarCode": None}
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": GROUPS + [stopped], "totalCount": 4}))
    _calendars(mock_api, [_cal("DEFAULT", 2026, "国家日历", 3, default=True), _cal("DEFAULT", 2027, "国家日历", 0, default=True),
                          _cal("NIGHT", 2026, "夜班日历", 2, active=False)])

    out = await _run("calendars")

    rows = {r["code"]: r for r in out.structured["items"]}
    assert set(rows) == {"DEFAULT", "NIGHT"}
    assert [(y["year"], y["entries"], y["default"]) for y in rows["DEFAULT"]["years"]] == [(2026, 3, True), (2027, 0, True)]
    assert rows["NIGHT"]["years"][0]["active"] is False and rows["NIGHT"]["missingNextYear"] is False
    assert [g["name"] for g in rows["NIGHT"]["groups"]] == ["夜班考勤", "旧考勤"] and rows["NIGHT"]["groups"][1]["active"] is False
    assert out.structured["groupsOnDefault"] == ["标准考勤", "停掉的组（已停用）"]


@pytest.mark.parametrize(("calendars", "missing_next_year"), [
    ([_cal("DEFAULT", 2026, "国家日历", 3), _cal("DEFAULT", 2027, "国家日历", 1)], False),
    ([_cal("DEFAULT", 2026, "国家日历", 3), _cal("DEFAULT", 2027, "国家日历", 1, active=False)], True),
], ids=["next-year-built", "next-year-stopped"])
async def test_calendar_warns_when_next_year_is_not_built_and_active(mock_api, monkeypatch, calendars, missing_next_year):
    monkeypatch.setattr(describe_common, "today", lambda: "2026-10-05")
    _groups(mock_api)
    _calendars(mock_api, calendars)

    out = await _run("calendars")

    item = out.structured["items"][0]
    assert item["missingNextYear"] is missing_next_year and out.structured["nextYear"] == 2027
    assert ("还没建" in out.text) is missing_next_year


async def test_no_calendars_are_said_plainly_and_every_calendar_is_asked_for(mock_api):
    _groups(mock_api)

    route = _calendars(mock_api, [])

    out = await _run("calendars")

    assert out.structured["items"] == [] and "没有节假日日历" in out.text
    assert route.calls.last.request.url.params["MaxResultCount"] == "200"


def _policy(kind, leave=None, basis=0, minimum=0, rounding=0, mode=0, lunch=False, unit=0, half_days=0, outside=False):
    return {"id": f"p-{kind}-{leave}", "kind": kind, "leaveType": leave, "durationBasis": basis, "minimumMinutes": minimum,
            "roundingMinutes": rounding, "roundingMode": mode, "deductLunch": lunch, "unit": unit, "countOutsideShift": outside,
            "minimumHalfDays": half_days}


async def test_request_policies_read_kind_basis_minimum_rounding_and_lunch(mock_api):
    mock_api.get("/api/attendance/request-policies").mock(return_value=httpx.Response(200, json={"items": [
        _policy(0, 2, basis=1, minimum=60, rounding=30, mode="Nearest", lunch=True), _policy("Outing", None), _policy(2, None, rounding=15, mode=2)]}))

    out = await _run("request_policies")

    rows = out.structured["items"]
    assert rows[0] == {"kind": "请假", "leaveType": "事假", "durationBasis": "按自然日", "minimumMinutes": 60, "roundingMinutes": 30,
                       "roundingMode": "四舍五入", "deductLunch": True, "unit": "按小时", "minimumDays": 0, "countOutsideShift": False}
    assert rows[1]["kind"] == "外出" and rows[1]["leaveType"] is None and rows[1]["durationBasis"] is None
    assert rows[2]["roundingMode"] == "向下"
    missing = out.structured["withoutPolicy"]
    assert "事假" not in missing and "外出" not in missing and "病假" in missing


# 按天的假别分钟起步与取整不生效，不能照列；班外照单据计入要说出来，HR 才知道事假为什么超过下班还计
async def test_request_policies_by_day_drop_minute_rules_and_name_outside_shift(mock_api):
    mock_api.get("/api/attendance/request-policies").mock(return_value=httpx.Response(200, json={"items": [
        _policy(0, 0, unit="Days", half_days=1), _policy(0, 3, unit="Days", half_days=2), _policy(0, 2, minimum=60, outside=True)]}))

    out = await _run("request_policies")

    sick = next(line for line in out.text.splitlines() if "病假" in line)
    maternity = next(line for line in out.text.splitlines() if "产假" in line)
    personal = next(line for line in out.text.splitlines() if "事假" in line)
    assert "起步 0.5 天" in sick and "分钟" not in sick
    assert "起步 1 天" in maternity
    assert "起步 60 分钟" in personal and "照单据计入" in personal


async def test_no_request_policies_are_said_plainly(mock_api):
    mock_api.get("/api/attendance/request-policies").mock(return_value=httpx.Response(200, json={"items": []}))

    out = await _run("request_policies")

    assert out.structured["items"] == [] and "没有申请口径" in out.text


async def test_import_mappings_list_wecom_names_and_unmapped_system_leave_types(mock_api):
    mock_api.get("/api/attendance/import-mappings/leave-types").mock(return_value=httpx.Response(200, json={"map": {"事假": 2, "年休假": "Annual", "病假": 0}}))

    out = await _run("import_mappings")

    rows = {r["wecomName"]: r["leaveType"] for r in out.structured["items"]}
    assert rows == {"事假": "事假", "年休假": "年假", "病假": "病假"}
    assert "产假" in out.structured["unmappedLeaveTypes"] and "事假" not in out.structured["unmappedLeaveTypes"]


async def test_empty_import_mapping_says_every_leave_row_will_fail(mock_api):
    mock_api.get("/api/attendance/import-mappings/leave-types").mock(return_value=httpx.Response(200, json={"map": {}}))

    out = await _run("import_mappings")

    assert out.structured["items"] == [] and "没有任何请假类型映射" in out.text and "导入时都会失败" in out.text


READS = {"settings": ("/api/attendance/settings", "模块设置"), "calendars": ("/api/attendance/holiday-calendars", "节假日日历"),
         "request_policies": ("/api/attendance/request-policies", "申请口径"), "import_mappings": ("/api/attendance/import-mappings/leave-types", "导入映射")}


async def test_forbidden_reads_say_who_to_ask_and_expired_token_is_not_swallowed(mock_api):
    for what, (path, label) in READS.items():
        mock_api.get(path).mock(return_value=httpx.Response(403))
        out = await _run(what)
        assert out.is_error and out.structured["outcome"] == "forbidden" and f"没有查看{label}的权限" in out.text

        mock_api.get(path).mock(return_value=httpx.Response(401))
        with pytest.raises(Unauthorized):
            await _run(what)
