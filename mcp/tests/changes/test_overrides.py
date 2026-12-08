import json

import httpx
import pytest

from hrc_mcp.backend import BackendError, HrcApi
from hrc_mcp.changes import overrides
from hrc_mcp.periods import parse_periods
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import apply_change, preview_change
from tests.schema_check import assert_matches_output_schema
from tests.tools.fixtures import mock_employee

BASE = "http://host:8080"
PERIODS_RAW = [{"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0}]
PERIODS = parse_periods(PERIODS_RAW)
SHIFTS = {"items": [{"id": "s1", "name": "白班", "code": "S1"}], "totalCount": 1}


def preview_route(mock_api, plan):
    return mock_api.post("/api/attendance/schedule-overrides/batch/preview").mock(return_value=httpx.Response(200, json=plan))


def no_results(mock_api):
    """改成休息的天还没有核算周期：打卡人数一行写「当天还没有核算结果」。"""
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": []}))
    mock_api.route(method="GET", path__regex=r"^/api/attendance/schedules/groups/[^/]+$").mock(return_value=httpx.Response(200, json={"items": []}))


def punch_facts(mock_api, punched: dict[str, set[str]]):
    """2026-09 已核算；punched：日期 → 当天有打卡的员工 id。返回 day-facts 路由，好查问了哪些人。"""
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS_RAW}))

    def facts(request):
        if request.url.params.get("SkipCount") != "0":
            return httpx.Response(200, json={"items": []})
        wanted = request.url.params.get_list("EmployeeIds")
        return httpx.Response(200, json={"items": [{"employeeId": e, "date": f"{d}T00:00:00", "punchCount": 2 if e in ids else 0}
                                                   for d, ids in punched.items() for e in wanted]})
    return mock_api.get("/api/attendance/periods/2026-09/day-facts").mock(side_effect=facts)


def plan_day(eid, name, account, date, changed=True):
    return {"employeeId": eid, "employeeName": name, "weComAccount": account, "date": date, "fromKind": 0, "fromShiftName": "白班",
            "toKind": 1, "toShiftName": None, "changed": changed, "calculated": True, "closed": False}


async def test_pinning_only_needs_no_recalculation_from_preview_to_apply(mock_api):
    # 一天都不变的登记只是钉住排班：不提重算、不列可重算月份，提交后也不提重算
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS_RAW}))
    same = {"employeeId": "e1", "employeeName": "张三", "weComAccount": "zhangsan", "fromKind": 0, "fromShiftName": "白班", "toKind": 0, "toShiftName": "白班",
            "changed": False, "calculated": True, "closed": False}
    preview_route(mock_api, {"days": [{**same, "date": "2026-09-10"}, {**same, "date": "2026-09-11"}], "changedDays": 0, "unchangedDays": 2, "closedDays": 0,
                             "calculatedDays": 2, "employees": 1, "from": "2026-09-10", "to": "2026-09-11"})
    mock_api.post("/api/attendance/schedule-overrides/batch").mock(return_value=httpx.Response(200, json={"items": []}))
    store = PreviewStore()
    preview_change.STORE = apply_change.STORE = store

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "schedule_override", "params": {
        "employees": ["张三"], "date_from": "2026-09-10", "date_to": "2026-09-11", "kind": "上班"}})

    impact = out.structured["impact"]
    assert out.structured["previewToken"] and impact["needsRecalculation"] is False and impact["months"] == {"open": [], "closed": []}
    assert "hrc_recalculate" not in out.text
    applied = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": out.structured["previewToken"]})
    assert applied.structured["applied"] is True and "hrc_recalculate" not in applied.text


async def test_rest_override_for_employees_names_who_punched_on_the_changed_days(mock_api):
    # 张三 09-10、09-11 改成休息，09-10 打了卡；09-12 本来就休息（不变），那天的卡不算；10-12 所在月份还没核算
    mock_employee(mock_api)
    preview_route(mock_api, {"days": [plan_day("e1", "张三", "zhangsan", "2026-09-10"), plan_day("e1", "张三", "zhangsan", "2026-09-11"),
                                      plan_day("e1", "张三", "zhangsan", "2026-09-12", changed=False), plan_day("e1", "张三", "zhangsan", "2026-10-12")],
                             "changedDays": 3, "unchangedDays": 1, "closedDays": 0, "calculatedDays": 2, "employees": 1, "from": "2026-09-10", "to": "2026-10-12"})
    facts = punch_facts(mock_api, {"2026-09-10": {"e1"}, "2026-09-11": set(), "2026-09-12": {"e1"}})

    out = await overrides.preview_schedule_override(HrcApi(BASE), "tok", {"employees": ["张三"], "date_from": "2026-09-10", "date_to": "2026-10-12", "kind": "休息"}, PERIODS)

    assert out.block_reason == ""
    assert out.structured["punchedOnRestDays"] == [{"date": "2026-09-10", "count": 1, "people": [{"name": "张三", "account": "zhangsan"}]},
                                                   {"date": "2026-09-11", "count": 0, "people": []},
                                                   {"date": "2026-10-12", "count": None, "reason": "notCalculated"}]
    assert facts.calls.last.request.url.params.get_list("EmployeeIds") == ["e1"]


async def test_rest_override_for_a_group_counts_punches_by_group_among_people_changed(mock_api):
    # 组里 4 人当天有排班，这次改成休息的是 e1–e3；e1、e2、e4 打了卡 → 只算 e1、e2
    mock_api.get("/api/attendance/attendance-groups").mock(
        return_value=httpx.Response(200, json={"items": [{"id": "g1", "name": "大小周考勤", "code": "G1"}], "totalCount": 1}))
    route = preview_route(mock_api, {"days": [plan_day(f"e{i}", f"员工{i}", f"u{i}", "2026-09-10") for i in (1, 2, 3)],
                             "changedDays": 3, "unchangedDays": 0, "closedDays": 0, "calculatedDays": 3, "employees": 3, "from": "2026-09-10", "to": "2026-09-10"})
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=httpx.Response(200, json={"items": [
        {"employeeId": f"e{i}", "date": "2026-09-10T00:00:00", "kind": 0, "attendanceGroupId": "g1"} for i in (1, 2, 3, 4)]}))
    punch_facts(mock_api, {"2026-09-10": {"e1", "e2", "e4"}})

    out = await overrides.preview_schedule_override(
        HrcApi(BASE), "tok", {"scope": "考勤组", "groups": ["大小周考勤"], "date_from": "2026-09-10", "kind": "休息"}, PERIODS)

    body = json.loads(route.calls.last.request.content)
    assert body["scope"] == 1 and body["targetIds"] == ["g1"]
    assert out.structured["punchedOnRestDays"] == [{"date": "2026-09-10", "count": 2, "byGroup": [{"group": "大小周考勤", "count": 2}]}]
    assert out.block_reason == ""


async def test_shift_name_is_resolved_to_a_shift_id_for_kind_workday(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFTS))
    plan = {"days": [{"employeeId": "e1", "employeeName": "张三", "weComAccount": "zhangsan", "date": "2026-09-10",
                      "fromKind": 1, "fromShiftName": None, "toKind": 0, "toShiftName": "白班", "changed": True, "calculated": False, "closed": False}],
            "changedDays": 1, "unchangedDays": 0, "closedDays": 0, "calculatedDays": 0, "employees": 1, "from": "2026-09-10", "to": "2026-09-10"}
    route = preview_route(mock_api, plan)

    await overrides.preview_schedule_override(HrcApi(BASE), "tok", {"employees": ["张三"], "date_from": "2026-09-10", "kind": "上班", "shift": "白班"}, PERIODS)

    body = json.loads(route.calls.last.request.content)
    assert body["kind"] == 0 and body["shiftId"] == "s1"


async def test_closed_days_are_reported_and_not_touched(mock_api):
    mock_employee(mock_api)
    no_results(mock_api)
    plan = {
        "days": [
            {"employeeId": "e1", "employeeName": "张三", "weComAccount": "zhangsan", "date": "2026-08-10",
             "fromKind": 0, "fromShiftName": "白班", "toKind": 1, "toShiftName": None, "changed": False, "calculated": True, "closed": True},
            {"employeeId": "e1", "employeeName": "张三", "weComAccount": "zhangsan", "date": "2026-08-11",
             "fromKind": 0, "fromShiftName": "白班", "toKind": 1, "toShiftName": None, "changed": True, "calculated": False, "closed": False},
        ],
        "changedDays": 1, "unchangedDays": 0, "closedDays": 1, "calculatedDays": 1, "employees": 1,
        "from": "2026-08-10", "to": "2026-08-11",
    }
    route = preview_route(mock_api, plan)

    out = await overrides.preview_schedule_override(HrcApi(BASE), "tok", {"employees": ["张三"], "date_from": "2026-08-10", "date_to": "2026-08-11", "kind": "休息"}, PERIODS)

    assert "已封账不动" in out.text_summary and out.block_reason == ""
    body = json.loads(route.calls.last.request.content)
    assert body["kind"] == 1 and body["scope"] == 0 and body["targetIds"] == ["e1"]


GROUPS = {"items": [
    {"id": "g6", "code": "G6", "name": "考勤组6", "isActive": True, "workPattern": {"type": 0, "shiftId": "s1", "restDays": [0, 6]}},
    {"id": "g7", "code": "G7", "name": "考勤组7", "isActive": True, "workPattern": {"type": 2, "shiftId": None, "sequence": ["s2", None, "s3", "s2"]}},
    {"id": "g8", "code": "G8", "name": "夜班组", "isActive": True, "workPattern": {"type": 0, "shiftId": "s9", "restDays": [0]}},
    {"id": "g9", "code": "G9", "name": "考勤组9", "isActive": True, "workPattern": {"type": 2, "shiftId": None, "sequence": ["s10", None, "s2"]}},
], "totalCount": 4}
SHIFT_LIST = {"items": [
    {"id": "s1", "name": "白班", "code": "S1", "segments": [{"index": 0, "start": "08:00:00", "end": "17:30:00"}]},
    {"id": "s2", "name": "早班", "code": "S2", "segments": [{"index": 0, "start": "06:00:00", "end": "12:00:00"}, {"index": 1, "start": "13:00:00", "end": "15:00:00"}]},
    {"id": "s3", "name": "弹性班", "code": "S3", "segments": []},
    {"id": "s9", "name": "夜班", "code": "S9", "segments": [{"index": 0, "start": "20:00:00", "end": "1.05:00:00"}]},
    {"id": "s10", "name": "白班 08:00-17:30", "code": "S10", "segments": [{"index": 0, "start": "08:00:00", "end": "17:30:00"}]},
], "totalCount": 5}


def rest_day(date, **extra):
    return {"employeeId": "e1", "employeeName": "张三", "weComAccount": "zhangsan", "date": date,
            "fromKind": 1, "fromShiftName": None, "toKind": 1, "toShiftName": None, "changed": False, "calculated": False, "closed": False, "unresolved": True, **extra}


ALL_UNRESOLVED = {"days": [rest_day("2026-09-26"), rest_day("2026-09-27")],
                  "changedDays": 0, "unchangedDays": 0, "closedDays": 0, "calculatedDays": 0, "unresolvedDays": 2, "employees": 1,
                  "from": "2026-09-26", "to": "2026-09-27"}
ROSTER = {"employees": [{"id": "e1", "name": "张三"}], "overrides": [],
          "days": [{"employeeId": "e1", "date": "2026-09-26", "kind": 1, "shiftId": None, "attendanceGroupId": "g6"},
                   {"employeeId": "e1", "date": "2026-09-27", "kind": 1, "shiftId": None, "attendanceGroupId": "g6"}]}
WORKDAY = {"employees": ["张三"], "date_from": "2026-09-26", "date_to": "2026-09-27", "kind": "上班"}


async def test_override_refusal_explains_rest_day_lists_shifts_and_issues_no_token(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS_RAW}))
    preview_route(mock_api, ALL_UNRESOLVED)
    roster = mock_api.get("/api/attendance/schedules/roster").mock(return_value=httpx.Response(200, json=ROSTER))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=GROUPS))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFT_LIST))
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "schedule_override", "params": WORKDAY})

    assert out.structured["refused"] is True and "previewToken" not in out.structured
    assert "09-26" in out.text and "09-27" in out.text
    # 只列这个人当天所在考勤组工作日用的班次，不列别的组的
    assert out.structured["impact"]["shiftOptions"] == [{"group": "考勤组6", "shifts": ["白班 08:00-17:30"]}]
    params = roster.calls.last.request.url.params
    assert params.get_list("EmployeeIds") == ["e1"] and params["From"] == "2026-09-26" and params["To"] == "2026-09-27"
    assert_matches_output_schema(preview_change.SPEC, out)

    # 排班总览取不到：照样拒绝，只是没有班次选项
    roster.mock(return_value=httpx.Response(500, json={"error": {"message": "boom"}}))
    out = await overrides.preview_schedule_override(HrcApi(BASE), "tok", WORKDAY, PERIODS)
    assert out.block_reason == "refused" and out.structured["shiftOptions"] == []
    assert "hrc_describe_config" in out.refuse_next


async def test_override_refusal_for_group_scope_lists_that_groups_cycle_shifts(mock_api):
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=GROUPS))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFT_LIST))
    roster = mock_api.get("/api/attendance/schedules/roster").mock(return_value=httpx.Response(200, json=ROSTER))
    plan = {**ALL_UNRESOLVED, "days": [rest_day("2026-09-26", fromKind=None, toKind=None)], "unresolvedDays": 1, "to": "2026-09-26"}
    preview_route(mock_api, plan)

    out = await overrides.preview_schedule_override(
        HrcApi(BASE), "tok", {"scope": "考勤组", "groups": ["考勤组7"], "date_from": "2026-09-26", "kind": "上班"}, PERIODS)

    assert out.block_reason == "refused"
    # 循环模式按序列里的班次去重，休息位不算
    assert out.structured["shiftOptions"] == [{"group": "考勤组7", "shifts": ["早班 06:00-12:00、13:00-15:00", "弹性班"]}]
    assert roster.call_count == 0


async def test_override_partially_unresolved_still_previews(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS_RAW}))
    mock_api.get("/api/attendance/schedules/roster").mock(return_value=httpx.Response(200, json=ROSTER))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=GROUPS))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFT_LIST))
    workday = {"employeeId": "e1", "employeeName": "张三", "weComAccount": "zhangsan", "fromKind": 0, "fromShiftName": "白班",
               "toKind": 1, "toShiftName": None, "changed": True, "calculated": False, "closed": False}
    plan = {"days": [{**workday, "date": "2026-09-24"}, {**workday, "date": "2026-09-25"}, rest_day("2026-09-26")],
            "changedDays": 2, "unchangedDays": 0, "closedDays": 0, "calculatedDays": 0, "unresolvedDays": 1, "employees": 1,
            "from": "2026-09-24", "to": "2026-09-26"}
    preview_route(mock_api, plan)
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "schedule_override", "params": {
        "employees": ["张三"], "date_from": "2026-09-24", "date_to": "2026-09-26", "kind": "上班"}})

    assert out.structured["refused"] is False and out.structured["outcome"] == "previewed"
    assert preview_change.STORE.take(out.structured["previewToken"]).kind == "schedule_override"
    # 改不了的那几天与拒绝时一样给出班次选项
    assert out.structured["impact"]["shiftOptions"] == [{"group": "考勤组6", "shifts": ["白班 08:00-17:30"]}]
    assert out.structured["impact"]["currentShifts"] == []
    assert_matches_output_schema(preview_change.SPEC, out)


def calendar_workday(employee_id, name, account, date="2026-09-27"):
    # 节假日日历的调休上班让这天现在是工作日，但考勤组作息这天休息：没给班次就改不了
    return {"employeeId": employee_id, "employeeName": name, "weComAccount": account, "date": date,
            "fromKind": 0, "fromShiftName": "白班 08:00-17:30", "toKind": 0, "toShiftName": "白班 08:00-17:30",
            "changed": False, "calculated": False, "closed": False, "unresolved": True}


async def test_override_refusal_on_a_calendar_workday_lists_the_current_shift(mock_api):
    mock_employee(mock_api)
    no_row = {**rest_day("2026-09-27", fromKind=None, toKind=None), "employeeId": "e3", "employeeName": "王五", "weComAccount": "wangwu"}
    plan = {"days": [calendar_workday("e1", "张三", "zhangsan"), calendar_workday("e2", "李四", "lisi"), no_row],
            "changedDays": 0, "unchangedDays": 0, "closedDays": 0, "calculatedDays": 0, "unresolvedDays": 3, "employees": 3,
            "from": "2026-09-27", "to": "2026-09-27"}
    preview_route(mock_api, plan)
    roster = {"employees": [], "overrides": [], "days": [
        {"employeeId": e, "date": "2026-09-27", "kind": 0, "shiftId": "s10", "attendanceGroupId": "g6"} for e in ("e1", "e2")]}
    mock_api.get("/api/attendance/schedules/roster").mock(return_value=httpx.Response(200, json=roster))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "g6", "code": "G6", "name": "考勤组6", "workPattern": {"type": 0, "shiftId": "s10", "restDays": [0, 6]}}]}))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFT_LIST))

    out = await overrides.preview_schedule_override(HrcApi(BASE), "tok", {**WORKDAY, "date_from": "2026-09-27", "date_to": "2026-09-27"}, PERIODS)

    assert out.block_reason == "refused"
    assert out.structured["currentShifts"] == [{"shift": "白班 08:00-17:30", "count": 2}]
    assert out.structured["shiftOptions"] == [{"group": "考勤组6", "shifts": ["白班 08:00-17:30"]}]


SHIFT_REQUIRED = {"error": {"code": "Attendance:010203", "message": "该日模式为休息，指定为工作日时必须指定班次。"}}


async def test_group_scope_backend_shift_required_becomes_the_same_refusal(mock_api):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS_RAW}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=GROUPS))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFT_LIST))
    mock_api.post("/api/attendance/schedule-overrides/batch/preview").mock(return_value=httpx.Response(403, json=SHIFT_REQUIRED))
    preview_change.STORE = PreviewStore()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "schedule_override", "params": {
        "scope": "考勤组", "groups": ["考勤组6"], "date_from": "2026-09-27", "kind": "上班"}})

    assert out.structured["outcome"] == "refused" and out.structured["refused"] is True and "previewToken" not in out.structured
    assert out.structured["impact"]["shiftOptions"] == [{"group": "考勤组6", "shifts": ["白班 08:00-17:30"]}]
    assert "010203" not in out.text and "Attendance:" not in out.text
    assert_matches_output_schema(preview_change.SPEC, out)


async def test_group_scope_other_backend_errors_still_surface(mock_api):
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=GROUPS))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFT_LIST))
    mock_api.post("/api/attendance/schedule-overrides/batch/preview").mock(
        return_value=httpx.Response(403, json={"error": {"code": "Attendance:010299", "message": "区间太长"}}))

    with pytest.raises(BackendError):
        await overrides.preview_schedule_override(
            HrcApi(BASE), "tok", {"scope": "考勤组", "groups": ["考勤组6"], "date_from": "2026-09-27", "kind": "上班", "shift": "白班"}, PERIODS)


@pytest.fixture(autouse=True)
def roster_without_groups(mock_api):
    """汇总要按考勤组分人：默认排班总览里没有这些人的排班行（组没取到）；要具体的组时同一路径重新 mock 即覆盖。"""
    mock_api.get("/api/attendance/schedules/roster").mock(return_value=httpx.Response(200, json={"days": []}))


ONE_GROUP = {"items": [{"id": "g1", "name": "大小周考勤", "code": "G1", "workPattern": {"type": 0, "shiftId": "s1", "restDays": [0]}}], "totalCount": 1}


def group_members(mock_api, ids, date="2026-09-10"):
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=httpx.Response(200, json={"items": [
        {"employeeId": e, "date": f"{date}T00:00:00", "kind": 0, "attendanceGroupId": "g1"} for e in ids]}))


def people_to_rest(n, date="2026-09-10"):
    return {"days": [plan_day(f"e{i}", f"员工{i}", f"u{i}", date) for i in range(1, n + 1)],
            "changedDays": n, "unchangedDays": 0, "closedDays": 0, "calculatedDays": n, "employees": n, "from": date, "to": date}


async def test_override_preview_summary_by_group(mock_api):
    # 两个组：考勤组6 的 e1（两天）、e2，考勤组7 的 e3，都从工作日改成休息日；人数按人算，不按天
    no_results(mock_api)
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=GROUPS))
    preview_route(mock_api, {"days": [plan_day("e1", "张三", "zhangsan", "2026-09-10"), plan_day("e1", "张三", "zhangsan", "2026-09-11"),
                                      plan_day("e2", "李四", "lisi", "2026-09-10"), plan_day("e3", "王五", "wangwu", "2026-09-10")],
                             "changedDays": 4, "unchangedDays": 0, "closedDays": 0, "calculatedDays": 4, "employees": 3, "from": "2026-09-10", "to": "2026-09-11"})
    mock_api.get("/api/attendance/schedules/roster").mock(return_value=httpx.Response(200, json={"employees": [], "overrides": [], "days": [
        {"employeeId": e, "date": d, "kind": 0, "shiftId": "s1", "attendanceGroupId": g}
        for e, d, g in [("e1", "2026-09-10", "g6"), ("e1", "2026-09-11", "g6"), ("e2", "2026-09-10", "g6"), ("e3", "2026-09-10", "g7")]]}))

    out = await overrides.preview_schedule_override(
        HrcApi(BASE), "tok", {"scope": "考勤组", "groups": ["考勤组6", "考勤组7"], "date_from": "2026-09-10", "date_to": "2026-09-11", "kind": "休息"}, PERIODS)

    assert out.structured["summary"] == [{"group": "考勤组6", "from": "工作日（白班）", "to": "休息日", "people": 2},
                                         {"group": "考勤组7", "from": "工作日（白班）", "to": "休息日", "people": 1}]


async def test_override_rows_attention_first(mock_api):
    # 当天打了卡的（u4、u5）在最前，其次改不了的（u3）、已封账的（u2），其余（u1）按原顺序；u2 也打了卡但已封账不改，不算
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=ONE_GROUP))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFT_LIST))
    days = [plan_day("e1", "员工1", "u1", "2026-09-10"), {**plan_day("e2", "员工2", "u2", "2026-09-10", changed=False), "closed": True},
            {**plan_day("e3", "员工3", "u3", "2026-09-10", changed=False), "unresolved": True},
            plan_day("e4", "员工4", "u4", "2026-09-10"), plan_day("e5", "员工5", "u5", "2026-09-10")]
    preview_route(mock_api, {"days": days, "changedDays": 3, "unchangedDays": 0, "closedDays": 1, "calculatedDays": 3, "unresolvedDays": 1,
                             "employees": 5, "from": "2026-09-10", "to": "2026-09-10"})
    group_members(mock_api, ["e1", "e2", "e3", "e4", "e5"])
    punch_facts(mock_api, {"2026-09-10": {"e2", "e4", "e5"}})

    out = await overrides.preview_schedule_override(
        HrcApi(BASE), "tok", {"scope": "考勤组", "groups": ["大小周考勤"], "date_from": "2026-09-10", "kind": "休息"}, PERIODS)

    rows = out.structured["rows"]
    assert [r["account"] for r in rows] == ["u4", "u5", "u3", "u2", "u1"]
    assert [r["punched"] for r in rows] == [True, True, None, None, False]
    assert [r["status"] for r in rows] == ["会变", "会变", "改不了", "已封账", "会变"]
    assert out.structured["truncated"] == 0


def _download_store():
    from hrc_mcp.download_store import DownloadStore
    from hrc_mcp.tools import export
    export.STORE = DownloadStore()
    export.RESOURCE_URL = "http://10.0.0.10/mcp"
    return export.STORE


async def test_override_large_preview_has_xlsx(mock_api):
    from io import BytesIO

    from openpyxl import load_workbook
    from starlette.applications import Starlette
    from starlette.testclient import TestClient

    from hrc_mcp.download import make_download_route

    ids = [f"e{i}" for i in range(1, 61)]
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS_RAW}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=ONE_GROUP))
    preview_route(mock_api, people_to_rest(60))
    group_members(mock_api, ids)
    punch_facts(mock_api, {"2026-09-10": {"e58", "e59"}})
    preview_change.STORE = PreviewStore()
    downloads = _download_store()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "schedule_override", "params": {
        "scope": "考勤组", "groups": ["大小周考勤"], "date_from": "2026-09-10", "kind": "休息"}})

    impact = out.structured["impact"]
    assert len(impact["rows"]) == 40 and impact["truncated"] == 20
    assert [r["account"] for r in impact["rows"][:2]] == ["u58", "u59"]
    # 导出不影响预览令牌
    assert preview_change.STORE.take(out.structured["previewToken"]).kind == "schedule_override"
    link = impact["detailDownload"]
    assert link["expiresInSeconds"] == 600 and link["url"].startswith("http://10.0.0.10/mcp/download/")
    assert link["url"] in out.text
    assert_matches_output_schema(preview_change.SPEC, out)

    client = TestClient(Starlette(routes=[make_download_route(downloads, HrcApi(BASE))]))
    path = "/mcp/download/" + link["url"].rsplit("/", 1)[1]
    got = client.get(path)
    assert got.status_code == 200 and got.headers["content-type"].startswith("application/vnd.openxmlformats")
    sheet = load_workbook(BytesIO(got.content)).active
    table = [list(r) for r in sheet.iter_rows(values_only=True)]
    assert len(table) == 61
    by_account = {r[1]: r for r in table[1:]}
    assert by_account["u58"][2:] == ["大小周考勤", "2026-09-10", "工作日（白班）", "休息日", "是", "会变"]
    assert by_account["u1"][6] == "否"
    assert client.get(path).status_code == 404


async def test_override_preview_for_162_people_fits_the_result_budget(mock_api):
    # 大小周考勤 162 人 09-27 改休息、16 人当天打了卡：整个结果（文字 + 结构化）在单次 25000 字符预算内
    n, date = 162, "2026-09-27"
    ids = [f"3a1f{i:04d}-0000-4000-8000-0000000{i:05d}" for i in range(n)]
    punched = set(ids[5::10][:16])
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS_RAW}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=ONE_GROUP))
    preview_route(mock_api, {"days": [{**plan_day(e, f"员工{i:03d}", f"WeComUser{i:04d}", date), "fromShiftName": "大小周白班 08:30-18:00"}
                                      for i, e in enumerate(ids)],
                             "changedDays": n, "unchangedDays": 0, "closedDays": 0, "calculatedDays": n, "employees": n, "from": date, "to": date})
    group_members(mock_api, ids, date)
    punch_facts(mock_api, {date: punched})
    preview_change.STORE = PreviewStore()
    _download_store()

    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "schedule_override", "params": {
        "scope": "考勤组", "groups": ["大小周考勤"], "date_from": date, "kind": "休息"}})

    impact = out.structured["impact"]
    assert impact["summary"] == [{"group": "大小周考勤", "from": "工作日（大小周白班 08:30-18:00）", "to": "休息日", "people": n}]
    assert sum(r["punched"] is True for r in impact["rows"]) == 16 and all(r["punched"] for r in impact["rows"][:16])
    assert len(impact["rows"]) == 40 and impact["truncated"] == n - 40
    assert len(out.text) + len(json.dumps(out.structured, ensure_ascii=False)) < 25000
    day_lines = [ln for ln in out.text.splitlines() if ln.startswith(f"  {date[5:]} ")]
    assert len(day_lines) == 16


async def test_override_preview_without_attention_rows_samples_a_few_and_small_ones_have_no_xlsx(mock_api):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS_RAW}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json=ONE_GROUP))
    plan = preview_route(mock_api, people_to_rest(60))
    group_members(mock_api, [f"e{i}" for i in range(1, 61)])
    punch_facts(mock_api, {})
    downloads = _download_store()
    params = {"scope": "考勤组", "groups": ["大小周考勤"], "date_from": "2026-09-10", "kind": "休息"}

    out = await overrides.preview_schedule_override(HrcApi(BASE), "tok", params, PERIODS)
    assert len(out.structured["rows"]) == 40 and out.structured["truncated"] == 20
    assert len([ln for ln in out.text_summary.splitlines() if ln.startswith("  09-10 ")]) == 5

    plan.mock(return_value=httpx.Response(200, json=people_to_rest(10)))
    downloads._entries.clear()
    out = await overrides.preview_schedule_override(HrcApi(BASE), "tok", params, PERIODS)
    assert len(out.structured["rows"]) == 10 and out.structured["truncated"] == 0
    assert "detailDownload" not in out.structured and not downloads._entries
