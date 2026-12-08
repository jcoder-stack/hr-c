import json

import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import preview_change

from .test_preview_change import BASE, GROUP, PERIODS

SHIFTS = {"items": [{"id": "s1", "code": "S1", "name": "标准班"}, {"id": "s2", "code": "S2", "name": "早班"}], "totalCount": 2}
SHIFT = {"id": "s1", "code": "S1", "name": "标准班", "type": 0, "lateToleranceMinutes": 5, "earlyLeaveToleranceMinutes": 5, "flexInStart": None, "flexInEnd": None,
         "workDurationMinutes": None, "lunchStart": "12:00:00", "lunchEnd": "13:00:00", "punchWindowStart": None, "punchWindowEnd": None, "requiredPunchCount": None,
         "overtimeStartTime": None, "segments": [{"index": 0, "start": "09:00:00", "end": "18:00:00"}]}
IMPACT = {"changedFields": ["X"], "days": 0, "employees": 0, "from": None, "to": None}


def _setup(mock_api):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [GROUP], "totalCount": 1}))
    mock_api.get("/api/attendance/attendance-groups/g1").mock(return_value=httpx.Response(200, json=GROUP))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFTS))
    mock_api.get("/api/attendance/shifts/s1").mock(return_value=httpx.Response(200, json=SHIFT))
    preview_change.STORE = PreviewStore()
    return (mock_api.post("/api/attendance/attendance-groups/g1/update/preview").mock(return_value=httpx.Response(200, json=IMPACT)),
            mock_api.post("/api/attendance/shifts/s1/update/preview").mock(return_value=httpx.Response(200, json=IMPACT)))


async def _group(changes):
    return await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "attendance_group_update", "params": {"group": "大小周考勤", "changes": changes}})


async def _shift(changes):
    return await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "shift_update", "params": {"shift": "标准班", "changes": changes}})


async def test_unknown_key_mixed_with_known_key_refuses_whole_change(mock_api):
    group_route, shift_route = _setup(mock_api)
    out = await _group({"makeup_deadline_hours": 48, "work_pattern": "循环"})
    assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured and "work_pattern" in out.text and not group_route.called
    out = await _shift({"late_tolerance_minutes": 10, "type": "弹性班"})
    assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured and "type" in out.text and not shift_route.called


async def test_unchanged_values_refuse_without_backend_call_or_token(mock_api):
    group_route, shift_route = _setup(mock_api)
    out = await _group({"makeup_deadline_hours": 72, "rest_days": ["日", "六"], "shift": "标准班", "settlement_mode": "系统核算"})
    assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured and not group_route.called
    out = await _shift({"late_tolerance_minutes": 5, "lunch_start": "12:00", "segments": [{"start": "09:00", "end": "18:00"}]})
    assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured and not shift_route.called
    out = await _group({})
    assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured and not group_route.called


async def test_unknown_values_are_refused_with_options_not_missing_param(mock_api):
    _setup(mock_api)
    out = await _group({"settlement_mode": "随便算"})
    assert out.structured["outcome"] == "refused" and "全勤推定" in out.text and not out.is_error


async def test_settlement_mode_and_weekday_aliases_reach_the_backend(mock_api):
    group_route, _ = _setup(mock_api)
    out = await _group({"settlement_mode": "全勤推定", "rest_days": ["周六"]})
    sent = json.loads(group_route.calls.last.request.content)
    assert sent["settlementMode"] == 2 and sent["workPattern"]["restDays"] == [6] and out.structured["previewToken"]


async def test_field_changes_list_old_and_new_in_ui_wording(mock_api):
    _setup(mock_api)
    out = await _group({"makeup_deadline_hours": None, "shift": "早班", "rest_days": ["六"], "settlement_mode": "人工核算", "late_absence_grace_minutes": 60})
    changes = {c["field"]: c for c in out.structured["impact"]["fieldChanges"]}
    assert set(changes) == {"makeup_deadline_hours", "shift", "rest_days", "settlement_mode"}
    assert (changes["makeup_deadline_hours"]["label"], changes["makeup_deadline_hours"]["from"], changes["makeup_deadline_hours"]["to"]) == ("补卡截止（小时）", "72", "未设 / 不限")
    assert (changes["shift"]["from"], changes["shift"]["to"]) == ("标准班", "早班")
    assert (changes["rest_days"]["from"], changes["rest_days"]["to"]) == ("周日、周六", "周六")
    assert (changes["settlement_mode"]["from"], changes["settlement_mode"]["to"]) == ("系统核算", "人工核算")
    shift = await _shift({"lunch_start": "12:30", "segments": [{"start": "08:30", "end": "18:00"}]})
    sc = {c["field"]: c for c in shift.structured["impact"]["fieldChanges"]}
    assert (sc["lunch_start"]["from"], sc["lunch_start"]["to"]) == ("12:00", "12:30") and sc["segments"]["to"] == "08:30~18:00"


CALENDARS = [{"id": "c1", "code": "CN", "year": 2026, "name": "国家法定节假日 2026", "isActive": True},
             {"id": "c2", "code": "CN", "year": 2027, "name": "国家法定节假日 2027", "isActive": True},
             {"id": "c3", "code": "SH", "year": 2026, "name": "上海日历", "isActive": True},
             {"id": "c4", "code": "DUP1", "year": 2026, "name": "重名日历", "isActive": True},
             {"id": "c5", "code": "DUP2", "year": 2027, "name": "重名日历", "isActive": True},
             {"id": "c6", "code": "OLD", "year": 2025, "name": "停用日历", "isActive": False}]


def _calendars(mock_api):
    # 考勤组只存日历编码、跨年生效，按编码去各年取日历：名称与编码在所有年份里找
    return mock_api.get("/api/attendance/holiday-calendars").mock(return_value=httpx.Response(200, json={"items": CALENDARS, "totalCount": len(CALENDARS)}))


async def test_calendar_name_resolves_to_its_code_and_both_sides_show_names(mock_api):
    group_route, _ = _setup(mock_api)
    _calendars(mock_api)
    out = await _group({"holiday_calendar_code": "国家法定节假日 2027"})
    assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured and not group_route.called

    out = await _group({"holiday_calendar_code": "上海日历"})
    assert json.loads(group_route.calls.last.request.content)["holidayCalendarCode"] == "SH" and out.structured["previewToken"]
    change = out.structured["impact"]["fieldChanges"][0]
    assert change["from"].startswith("国家法定节假日 202") and change["from"].endswith("（CN）") and change["to"] == "上海日历（SH）"

    out = await _group({"holiday_calendar_code": None})
    assert json.loads(group_route.calls.last.request.content)["holidayCalendarCode"] is None
    assert out.structured["impact"]["fieldChanges"][0]["to"] == "使用当年默认日历"


async def test_unknown_inactive_or_ambiguous_calendar_is_refused_listing_calendars(mock_api):
    group_route, _ = _setup(mock_api)
    _calendars(mock_api)
    for key in ("北京日历", "停用日历"):
        out = await _group({"holiday_calendar_code": key})
        assert out.structured["outcome"] == "unresolved" and "previewToken" not in out.structured and not group_route.called
        assert "上海日历（SH）" in out.text and "停用日历（OLD）" not in out.text
    out = await _group({"holiday_calendar_code": "重名日历"})
    assert out.structured["outcome"] == "unresolved" and not group_route.called
    assert "重名日历（DUP1）" in out.text and "重名日历（DUP2）" in out.text


BREAKS = [{"start": "10:00:00", "end": "10:10:00"}]


async def test_changing_another_field_keeps_existing_breaks(mock_api):
    _, route = _setup(mock_api)
    mock_api.get("/api/attendance/shifts/s1").mock(return_value=httpx.Response(200, json={**SHIFT, "restBreaks": BREAKS}))
    await _shift({"late_tolerance_minutes": 10})
    assert json.loads(route.calls.last.request.content)["restBreaks"] == BREAKS


async def test_breaks_are_replaced_as_a_whole_and_cleared_by_an_empty_list(mock_api):
    _, route = _setup(mock_api)
    mock_api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json={"standardWorkdayMinutes": 480}))
    mock_api.get("/api/attendance/shifts/s1").mock(return_value=httpx.Response(200, json={**SHIFT, "restBreaks": BREAKS}))
    out = await _shift({"rest_breaks": [{"start": "10:00", "end": "10:10"}]})
    assert out.structured["outcome"] == "refused"
    out = await _shift({"rest_breaks": [{"start": "15:30", "end": "15:40"}]})
    assert json.loads(route.calls.last.request.content)["restBreaks"] == [{"start": "15:30:00", "end": "15:40:00"}] and "10:00~10:10" in out.text
    await _shift({"rest_breaks": []})
    assert json.loads(route.calls.last.request.content)["restBreaks"] == []
    assert (await _shift({"rest_breaks": "10:00"})).structured["outcome"] == "refused"
