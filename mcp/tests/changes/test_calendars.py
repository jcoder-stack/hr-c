import json

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.changes import calendars, resolve
from hrc_mcp.periods import parse_periods

BASE = "http://host:8080"
PERIODS = parse_periods([{"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0}])

CALENDAR = {
    "id": "cal1", "code": "DEFAULT", "year": 2026, "name": "2026 默认日历",
    "entries": [
        {"date": "2026-10-01", "type": 0, "description": "国庆", "source": 1},
        {"date": "2026-10-09", "type": 2, "description": "国庆调休上班", "source": 0},
        {"date": "2026-06-20", "type": 2, "description": None, "source": 0},
    ],
    "exclusions": [],
}


def _mock_calendar_lookup(mock_api, items=(CALENDAR,)):
    mock_api.get("/api/attendance/holiday-calendars").mock(return_value=httpx.Response(200, json={"items": list(items), "totalCount": len(items)}))


def _items(rows: list[dict]) -> httpx.Response:
    return httpx.Response(200, json={"items": rows, "totalCount": len(rows)})


def _mock_punches(mock_api, by_day: dict[str, dict[str, tuple[int, ...]]], *, failing_days: tuple[str, ...] = ()):
    """by_day：日期 → {考勤组名: (排班人数, 其中当天有打卡人数[, 打卡的人里已有例外排班的人数])}；例外排班一半按员工、一半按考勤组排班覆盖给；
    核算周期只有 2026-09，别的月份算没核算；failing_days 的排班取不到。"""
    names = list(dict.fromkeys(n for groups in by_day.values() for n in groups))
    ids = {n: f"g{i}" for i, n in enumerate(names)}
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=_items([{"id": ids[n], "name": n} for n in names]))
    facts: dict[str, tuple[str, int]] = {}

    def schedules(request):
        gid, day = request.url.path.rsplit("/", 1)[1], request.url.params["From"]
        if day in failing_days:
            return httpx.Response(500, json={"error": {"code": "x", "message": "后端暂时不可用"}})
        name = next((n for n, i in ids.items() if i == gid), None)
        scheduled, punched, pinned = (*by_day.get(day, {}).get(name, (0, 0)), 0)[:3]
        rows = []
        for k in range(scheduled):
            eid = f"{gid}-{day}-{k}"
            facts[eid] = (day, 2 if k < punched else 0)
            decided = ("EmployeeOverride" if k % 2 else 1) if k < pinned else 3
            rows.append({"employeeId": eid, "date": f"{day}T00:00:00", "kind": 0, "shiftId": "s1", "attendanceGroupId": gid, "decidedBy": decided})
        return _items(rows)

    def day_facts(request):
        if request.url.params.get("SkipCount") != "0":
            return _items([])
        wanted = request.url.params.get_list("EmployeeIds")
        return _items([{"employeeId": e, "date": f"{facts[e][0]}T00:00:00", "punchCount": facts[e][1]} for e in wanted if e in facts])

    routes = {"schedules": mock_api.route(method="GET", path__regex=r"^/api/attendance/schedules/groups/[^/]+$").mock(side_effect=schedules)}
    mock_api.get("/api/attendance/periods").mock(return_value=_items([{"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0}]))
    mock_api.get("/api/attendance/periods/2026-09/day-facts").mock(side_effect=day_facts)
    return routes


def _mock_impact(mock_api, impact=None):
    impact = impact or {"changedFields": ["HolidayEntries"], "days": 0, "employees": 0, "from": None, "to": None}
    return mock_api.post("/api/attendance/holiday-calendars/cal1/entries/preview").mock(return_value=httpx.Response(200, json=impact))


async def test_set_and_remove_entries_are_merged_by_date_and_previewed(mock_api):
    _mock_calendar_lookup(mock_api)
    _mock_punches(mock_api, {})
    impact = {"changedFields": ["Entries"], "days": 120, "employees": 60, "from": "2026-06-20", "to": "2026-12-24"}
    route = mock_api.post("/api/attendance/holiday-calendars/cal1/entries/preview").mock(return_value=httpx.Response(200, json=impact))

    out = await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
        "calendar": "DEFAULT", "year": 2026,
        "set": [{"date": "2026-12-24", "type": "公司假日"}, {"date": "2026-06-20", "type": "补休"}],
        "remove_dates": ["2026-10-09"],
    }, PERIODS)

    body = json.loads(route.calls.last.request.content)
    assert body["exclusions"] == [] and body["recalculateAfterSave"] is False
    by_date = {e["date"]: e for e in body["entries"]}
    assert len(by_date) == 3
    assert by_date["2026-10-01"] == {"date": "2026-10-01", "type": 0, "description": "国庆", "source": 1}
    assert by_date["2026-12-24"] == {"date": "2026-12-24", "type": 1, "description": None, "source": 0}
    assert by_date["2026-06-20"] == {"date": "2026-06-20", "type": 3, "description": None, "source": 0}
    assert "2026-10-09" not in by_date

    assert out.block_reason == ""
    assert out.payload == {"calendarId": "cal1", "body": body}


async def test_removing_a_statutory_entry_is_refused(mock_api):
    _mock_calendar_lookup(mock_api)

    out = await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
        "calendar": "DEFAULT", "year": 2026, "remove_dates": ["2026-10-01"],
    }, PERIODS)

    assert out.block_reason == "refused"


async def test_removing_a_date_with_no_entry_or_asking_nothing_raises(mock_api):
    _mock_calendar_lookup(mock_api)

    with pytest.raises(resolve.ResolveError, match="2026-12-25"):
        await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
            "calendar": "DEFAULT", "year": 2026, "remove_dates": ["2026-12-25"],
        }, PERIODS)
    with pytest.raises(resolve.ResolveError):
        await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {"calendar": "DEFAULT", "year": 2026}, PERIODS)


NATIONAL = {**CALENDAR, "name": "国家法定节假日 2026"}


async def test_calendar_by_name_and_code_wins_over_another_calendars_name(mock_api):
    other = {**CALENDAR, "id": "cal2", "code": "SHANGHAI", "name": "上海日历"}
    _mock_calendar_lookup(mock_api, items=(other, NATIONAL))
    route = _mock_impact(mock_api)
    params = {"year": 2026, "set": [{"date": "2026-09-27", "type": "调休上班"}]}

    out = await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {**params, "calendar": "国家法定节假日 2026"}, PERIODS)
    assert route.called and out.payload["calendarId"] == "cal1" and out.block_reason == ""

    _mock_calendar_lookup(mock_api, items=({**CALENDAR, "id": "cal2", "code": "OTHER", "name": "DEFAULT"}, CALENDAR))
    out = await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {**params, "calendar": "DEFAULT"}, PERIODS)
    assert out.payload["calendarId"] == "cal1"


async def test_calendar_name_shared_by_two_calendars_is_refused_with_their_codes(mock_api):
    twin = {**NATIONAL, "id": "cal2", "code": "DEFAULT2"}
    _mock_calendar_lookup(mock_api, items=(NATIONAL, twin))
    route = _mock_impact(mock_api)

    with pytest.raises(resolve.ResolveError) as err:
        await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
            "calendar": "国家法定节假日 2026", "year": 2026, "set": [{"date": "2026-09-27", "type": "调休上班"}]}, PERIODS)

    assert "DEFAULT" in str(err.value) and "DEFAULT2" in str(err.value)
    assert not route.called


async def test_calendar_matching_neither_name_nor_code_lists_the_years_calendars(mock_api):
    other = {**CALENDAR, "id": "cal2", "code": "SHANGHAI", "name": "上海日历"}
    _mock_calendar_lookup(mock_api, items=(NATIONAL, other))

    with pytest.raises(resolve.ResolveError) as err:
        await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
            "calendar": "北京日历", "year": 2026, "set": [{"date": "2026-09-27", "type": "调休上班"}]}, PERIODS)

    assert "北京日历" in str(err.value) and "DEFAULT" in str(err.value) and "SHANGHAI" in str(err.value)


async def test_calendar_preview_no_english_field_names(mock_api):
    _mock_calendar_lookup(mock_api)
    _mock_impact(mock_api, {"changedFields": ["HolidayEntries"], "days": 120, "employees": 60, "from": "2026-09-27", "to": "2026-09-27"})

    out = await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
        "calendar": "DEFAULT", "year": 2026, "set": [{"date": "2026-09-27", "type": "调休上班"}]}, PERIODS)

    assert "HolidayEntries" not in out.text_summary
    assert out.structured["changedFields"] == ["HolidayEntries"] and out.structured["needsRecalculation"] is True


async def test_calendar_rest_day_lists_punched_by_group(mock_api):
    _mock_calendar_lookup(mock_api)
    _mock_impact(mock_api)
    _mock_punches(mock_api, {"2026-09-27": {"一线组": (60, 50), "二线组": (40, 30), "行政组": (20, 15), "仓储组": (10, 6), "休假组": (5, 0)}})

    out = await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
        "calendar": "DEFAULT", "year": 2026, "set": [{"date": "2026-09-27", "type": "公司假日"}]}, PERIODS)

    assert out.structured["punchedOnRestDays"] == [{"date": "2026-09-27", "count": 101, "pinned": 0, "byGroup": [
        {"group": "一线组", "count": 50}, {"group": "二线组", "count": 30}, {"group": "行政组", "count": 15}, {"group": "仓储组", "count": 6}]}]


async def test_calendar_rest_day_leaves_out_people_already_on_a_schedule_exception(mock_api):
    # 一线组 5 人打卡，其中 2 人当天已是例外排班（员工 / 考勤组排班覆盖）：日历改不动这 2 人，只算其余 3 人
    _mock_calendar_lookup(mock_api)
    _mock_impact(mock_api)
    _mock_punches(mock_api, {"2026-09-27": {"一线组": (8, 5, 2), "二线组": (4, 0, 0)}})

    out = await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
        "calendar": "DEFAULT", "year": 2026, "set": [{"date": "2026-09-27", "type": "公司假日"}]}, PERIODS)

    assert out.structured["punchedOnRestDays"] == [{"date": "2026-09-27", "count": 3, "pinned": 2, "byGroup": [{"group": "一线组", "count": 3}]}]


async def test_only_days_that_may_become_rest_get_a_punch_line(mock_api):
    # 10-01 原是法定节假日、改成公司假日仍是休息；10-09 删掉调休上班后按作息可能休息；09-27 改成调休上班不查打卡
    _mock_calendar_lookup(mock_api)
    _mock_impact(mock_api)
    routes = _mock_punches(mock_api, {"2026-10-01": {"一线组": (10, 3)}, "2026-10-09": {"一线组": (10, 8)}, "2026-09-27": {"一线组": (60, 50)}})

    out = await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
        "calendar": "DEFAULT", "year": 2026, "set": [{"date": "2026-10-01", "type": "公司假日"}, {"date": "2026-09-27", "type": "调休上班"}],
        "remove_dates": ["2026-10-09"]}, PERIODS)

    assert [r["date"] for r in out.structured["punchedOnRestDays"]] == ["2026-10-09"]
    assert {r.url.params["From"] for r, _ in routes["schedules"].calls} == {"2026-10-09"}


async def test_calendar_rest_day_without_results_or_unreachable_still_previews(mock_api):
    # 10 月还没核算；09-28 的排班取不到：预览照常，打卡人数一行说明情况
    _mock_calendar_lookup(mock_api)
    route = _mock_impact(mock_api)
    _mock_punches(mock_api, {"2026-10-12": {"一线组": (10, 0)}, "2026-09-28": {"一线组": (10, 5)}}, failing_days=("2026-09-28",))

    out = await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
        "calendar": "DEFAULT", "year": 2026,
        "set": [{"date": "2026-10-12", "type": "公司假日"}, {"date": "2026-09-28", "type": "公司假日"}]}, PERIODS)

    assert route.called and out.block_reason == ""
    rows = {r["date"]: r for r in out.structured["punchedOnRestDays"]}
    assert rows["2026-10-12"]["count"] is None and rows["2026-10-12"]["reason"] == "notCalculated"
    assert rows["2026-09-28"]["count"] is None and rows["2026-09-28"]["reason"] == "unavailable"
    assert "没取到" in out.text_summary


async def test_calendar_many_rest_days_list_up_to_the_cap(mock_api):
    days = [f"2026-09-{d:02d}" for d in range(21, 28)]
    _mock_calendar_lookup(mock_api)
    _mock_impact(mock_api)
    routes = _mock_punches(mock_api, {d: {"一线组": (4, 2)} for d in days})

    out = await calendars.preview_calendar_entries_update(HrcApi(BASE), "tok", {
        "calendar": "DEFAULT", "year": 2026, "set": [{"date": d, "type": "公司假日"} for d in days]}, PERIODS)

    assert [r["date"] for r in out.structured["punchedOnRestDays"]] == days[:calendars.REST_DAY_PUNCH_DATES]
    assert out.structured["restDaysNotListed"] == days[calendars.REST_DAY_PUNCH_DATES:]
    assert {r.url.params["From"] for r, _ in routes["schedules"].calls} == set(days[:calendars.REST_DAY_PUNCH_DATES])


async def test_calendar_create_preview_echoes_every_field(mock_api):
    out = await calendars.preview_calendar_create(HrcApi(BASE), "tok", {"code": "SHANGHAI", "year": 2027, "name": "上海日历"}, PERIODS)

    assert "影响面为空" in out.text_summary
    assert "编码 SHANGHAI" in out.text_summary
    assert "年份 2027" in out.text_summary
    assert "名称 上海日历" in out.text_summary
    assert out.payload["body"] == {"code": "SHANGHAI", "year": 2027, "name": "上海日历", "isActive": True}
