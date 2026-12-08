import httpx
import jsonschema
import pytest

from hrc_mcp.backend import HrcApi, Unauthorized
from hrc_mcp.tools import describe_config
from hrc_mcp.tools.describe import common as describe_common

BASE = "http://host:8080"
SHIFT = {"id": "s1", "code": "DX", "name": "大小周班", "type": 1, "lateToleranceMinutes": 0, "earlyLeaveToleranceMinutes": 0,
         "segments": [{"index": 0, "start": "08:00:00", "end": "18:00:00"}], "flexInStart": "08:00:00", "flexInEnd": "09:00:00",
         "workDurationMinutes": 480, "lunchStart": "12:00:00", "lunchEnd": "13:30:00"}
GROUP = {"id": "g1", "code": "G1", "name": "大小周考勤", "isActive": True, "workPattern": {"type": 1, "shiftId": "s1", "restDays": [0, 6], "altRestDays": [0]},
         "holidayCalendarCode": "CN-2026", "makeupDeadlineHours": None, "settlementMode": 0, "lateAbsenceGraceMinutes": 60, "lateAbsenceStepMinutes": None,
         "earlyLeaveAbsenceGraceMinutes": None, "earlyLeaveAbsenceStepMinutes": None}
RULE = {"id": "r1", "attendanceGroupId": "g1", "departmentId": None, "tagId": "t1", "tagName": "夜班组", "priority": 10, "includeSubDepartments": False,
        "effectiveDate": "2026-07-01", "expiryDate": None, "excludedEmployeeIds": ["x"], "isTagTarget": True}
EMP = {"id": "e1", "name": "张三", "status": 0, "externalIds": [{"provider": 0, "value": "zhangsan"}], "departments": [{"departmentId": "d1", "path": ["公司", "研发中心", "平台组"]}]}


async def test_groups_read_out_unset_rules_as_unset_and_fall_back_to_the_calendar_code(mock_api):
    group = {**GROUP, "workPattern": {"type": 1, "shiftId": "s1", "restDays": [0], "altRestDays": [6, 0], "anchorDate": "2026-01-05"}}
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [group], "totalCount": 1}))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"items": [SHIFT], "totalCount": 1}))
    cal = mock_api.get("/api/attendance/holiday-calendars").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "c1", "code": "CN-2026", "year": 2026, "name": "中国大陆法定假日"}]}))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "groups"})

    g = out.structured["items"][0]
    assert g["name"] == "大小周考勤" and g["pattern"] == "大小周" and g["shift"] == "大小周班" and g["altRestDays"] == ["六", "日"]
    assert g["lateAbsenceGraceMinutes"] == 60 and g["lateAbsenceStepMinutes"] is None and g["makeupDeadlineHours"] is None
    assert g["calendarCode"] == "CN-2026"
    assert "未设补卡时限" in out.text and "早退折算旷工：未设" in out.text and "中国大陆法定假日" in out.text

    cal.mock(return_value=httpx.Response(500))
    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "groups"})
    assert "日历 CN-2026" in out.text


async def test_employee_explains_the_winning_tag_rule(mock_api):
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [EMP], "totalCount": 1}))
    mock_api.get("/api/attendance/schedules").mock(return_value=httpx.Response(200, json={"items": []}))
    mock_api.get("/api/attendance/schedules/resolve").mock(return_value=httpx.Response(200, json={"attendanceGroupId": "g1", "assignmentSource": 3}))
    mock_api.get("/api/attendance/attendance-groups/g1").mock(return_value=httpx.Response(200, json=GROUP))
    mock_api.get("/api/attendance/assignments").mock(return_value=httpx.Response(200, json={"items": [{"id": "a1", "employeeId": "e1", "attendanceGroupId": "g1", "source": 3, "ruleId": "r1", "effectiveDate": "2026-07-01", "expiryDate": None}], "totalCount": 1}))
    mock_api.get("/api/attendance/assignment-rules/r1").mock(return_value=httpx.Response(200, json=RULE))
    mock_api.get("/api/attendance/assignment-rules").mock(return_value=httpx.Response(200, json={"items": [RULE], "totalCount": 1}))
    mock_api.get("/api/attendance/assignments/scenarios").mock(return_value=httpx.Response(200, json={"items": []}))
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": []}))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "employee", "query": "zhangsan"})

    s = out.structured
    assert s["outcome"] == "found" and s["group"] == "大小周考勤" and s["source"] == "标签规则"
    assert s["rule"]["target"] == "夜班组" and s["rule"]["priority"] == 10


async def test_employee_in_rule_conflict_is_told_why_there_is_no_department_assignment(mock_api):
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [EMP], "totalCount": 1}))
    mock_api.get("/api/attendance/schedules").mock(return_value=httpx.Response(200, json={"items": []}))
    mock_api.get("/api/attendance/schedules/resolve").mock(return_value=httpx.Response(204))
    mock_api.get("/api/attendance/assignments").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    mock_api.get("/api/attendance/assignment-rules").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    mock_api.get("/api/attendance/assignments/scenarios").mock(return_value=httpx.Response(200, json={"items": [{"employeeId": "e1", "ruleId": "r9"}]}))
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": []}))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "employee", "query": "zhangsan"})

    assert out.structured["group"] is None and out.structured["conflict"] is True
    assert "规则冲突" in out.text


async def test_roster_sourced_employee_is_told_to_change_the_roster_not_the_rules(mock_api):
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [EMP], "totalCount": 1}))
    mock_api.get("/api/attendance/schedules").mock(return_value=httpx.Response(200, json={"items": []}))
    mock_api.get("/api/attendance/schedules/resolve").mock(return_value=httpx.Response(200, json={"attendanceGroupId": "g1", "assignmentSource": 4}))
    mock_api.get("/api/attendance/attendance-groups/g1").mock(return_value=httpx.Response(200, json=GROUP))
    mock_api.get("/api/attendance/assignments").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "a0", "employeeId": "e1", "attendanceGroupId": "g1", "source": 3, "ruleId": "r1", "effectiveDate": "2026-01-01", "expiryDate": None},
        {"id": "a1", "employeeId": "e1", "attendanceGroupId": "g1", "source": 4, "effectiveDate": "2026-09-01", "expiryDate": "2026-09-30"}], "totalCount": 2}))
    mock_api.get("/api/attendance/assignment-rules").mock(return_value=httpx.Response(200, json={"items": [RULE], "totalCount": 1}))
    mock_api.get("/api/attendance/assignments/scenarios").mock(return_value=httpx.Response(200, json={"items": []}))
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": []}))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "employee", "query": "zhangsan"})

    assert out.structured["source"] == "花名册"
    assert out.structured["roster"] == {"effectiveDate": "2026-09-01", "expiryDate": "2026-09-30"}
    assert "改规则" not in out.text.split("④")[1]


GROUP_B = {**GROUP, "id": "g2", "code": "G2", "name": "标准考勤"}


def _past_date_routes(mock_api, rows, resolved):
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [EMP], "totalCount": 1}))
    schedules = mock_api.get("/api/attendance/schedules").mock(return_value=httpx.Response(200, json={"items": rows}))
    resolve = mock_api.get("/api/attendance/schedules/resolve").mock(return_value=httpx.Response(200, json=resolved))
    mock_api.get("/api/attendance/attendance-groups/g1").mock(return_value=httpx.Response(200, json=GROUP))
    mock_api.get("/api/attendance/attendance-groups/g2").mock(return_value=httpx.Response(200, json=GROUP_B))
    assignments = mock_api.get("/api/attendance/assignments").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "a1", "employeeId": "e1", "attendanceGroupId": "g1", "source": 4, "effectiveDate": "2026-09-01", "expiryDate": "2026-09-30"}], "totalCount": 1}))
    mock_api.get("/api/attendance/assignment-rules").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    mock_api.get("/api/attendance/assignments/scenarios").mock(return_value=httpx.Response(200, json={"items": []}))
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": []}))
    return schedules, resolve, assignments


def _row(d: str, group: str = "g1", source=4) -> dict:
    return {"id": "s-" + d, "employeeId": "e1", "date": d, "kind": 0, "attendanceGroupId": group, "assignmentSource": source}


async def test_past_date_reads_that_days_schedule_and_falls_back_to_current_config_when_unscheduled(mock_api):
    schedules, resolve, _ = _past_date_routes(mock_api, [_row("2026-09-10", "g1", 3)], {"attendanceGroupId": "g2", "assignmentSource": 0})
    assignments = mock_api.get("/api/attendance/assignments").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "a1", "employeeId": "e1", "attendanceGroupId": "g2", "source": 3, "ruleId": "r1", "effectiveDate": "2026-07-01", "expiryDate": None}], "totalCount": 1}))
    mock_api.get("/api/attendance/assignment-rules/r1").mock(return_value=httpx.Response(200, json={**RULE, "attendanceGroupId": "g2"}))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "employee", "query": "zhangsan", "date": "2026-09-10"})

    assert schedules.calls.last.request.url.params["From"] == "2026-09-10" and schedules.calls.last.request.url.params["To"] == "2026-09-10"
    assert resolve.calls.last.request.url.params["date"] == "2026-09-10"
    assert assignments.calls.last.request.url.params["ActiveOn"] == "2026-09-10"
    s = out.structured
    assert s["date"] == "2026-09-10" and s["group"] == "大小周考勤" and s["rule"]["group"] == "标准考勤" and s["currentConfigGroup"] == "标准考勤"

    _past_date_routes(mock_api, [], {"attendanceGroupId": "g1", "assignmentSource": 4})
    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "employee", "query": "zhangsan", "date": "2026-09-10"})
    assert out.structured["scheduled"] is False and out.structured["group"] == "大小周考勤"


@pytest.mark.parametrize("arguments", [
    {"what": "employee", "query": "zhangsan", "date": "2026-09-10", "period": "2026-09"},
], ids=["date-and-period-together"])
async def test_bad_input_is_refused(mock_api, arguments):
    out = await describe_config.run(HrcApi(BASE), "tok", arguments)

    assert out.is_error and out.structured["outcome"] == "bad_input"


async def test_period_lists_group_segments(mock_api, monkeypatch):
    rows = [_row(f"2026-09-{d:02d}") for d in range(1, 15)] + [_row(f"2026-09-{d:02d}", "g2", 0) for d in range(15, 31) if d != 20]
    schedules, _, _ = _past_date_routes(mock_api, rows, None)
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [
        {"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0}]}))

    monkeypatch.setattr(describe_common, "today", lambda: "2026-10-04")

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "employee", "query": "zhangsan", "period": "2026-09"})

    assert "截至 2026-10-04" in out.text.split("②")[0]

    assert schedules.calls.last.request.url.params["From"] == "2026-09-01" and schedules.calls.last.request.url.params["To"] == "2026-09-30"
    assert out.structured["segments"] == [
        {"from": "2026-09-01", "to": "2026-09-14", "group": "大小周考勤", "source": "花名册"},
        {"from": "2026-09-15", "to": "2026-09-19", "group": "标准考勤", "source": "手工分配"},
        {"from": "2026-09-20", "to": "2026-09-20", "group": None, "source": None},
        {"from": "2026-09-21", "to": "2026-09-30", "group": "标准考勤", "source": "手工分配"}]


def _rules_world(mock_api, rules):
    mock_api.get("/api/attendance/assignment-rules").mock(return_value=httpx.Response(200, json={"items": rules, "totalCount": len(rules)}))
    mock_api.get("/api/attendance/attendance-groups/g1").mock(return_value=httpx.Response(200, json=GROUP))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [GROUP], "totalCount": 1}))
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": []}))


def _excluded(n):
    return [{"employeeId": f"e{i}", "employeeName": f"员工{i}", "weComAccount": f"acct{i}"} for i in range(n)]


async def test_rules_list_excluded_people_by_name_and_account_capped_at_twenty(mock_api):
    _rules_world(mock_api, [{**RULE, "excludedEmployeeIds": [f"e{i}" for i in range(25)]}, {**RULE, "id": "r2", "tagName": "白班组", "excludedEmployeeIds": []}])
    excluded = _excluded(25)
    excluded[0] = {"employeeId": "e0", "employeeName": "员工0", "employeeNo": "N001", "weComAccount": None}
    route = mock_api.get("/api/attendance/assignment-rules/r1/members").mock(return_value=httpx.Response(200, json={"assigned": [], "excluded": excluded, "overriddenByManual": []}))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "rules"})

    assert route.call_count == 1
    first, second = out.structured["items"]
    assert len(first["excluded"]) == 20 and first["excluded"][:2] == [{"name": "员工0", "account": None}, {"name": "员工1", "account": "acct1"}]
    assert second["excluded"] == []
    assert "等 25 人" in out.text and "员工20" not in out.text and "N001" not in out.text and "r1" not in out.text


async def test_tags_list_direct_members_by_account_and_department_path(mock_api):
    mock_api.get("/api/attendance/employee-tags").mock(return_value=httpx.Response(200, json={"items": [{"id": "t1", "name": "夜班组", "isActive": True, "memberCount": 2, "ruleCount": 0}], "totalCount": 1}))
    mock_api.get("/api/attendance/employee-tags/t1/members").mock(return_value=httpx.Response(200, json={"rows": [
        {"id": "m1", "employeeId": "e1", "employeeName": "张三", "employeeNo": "E001", "weComAccount": "zhangsan"},
        {"id": "m3", "employeeId": "e2", "employeeName": "李四", "employeeNo": "E002", "weComAccount": None},
        {"id": "m2", "departmentId": "d1", "departmentName": "平台组", "includeSubDepartments": True}]}))
    employees_route = mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [EMP], "totalCount": 1}))
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "c", "name": "公司", "parentId": None}, {"id": "p", "name": "研发中心", "parentId": "c"}, {"id": "d1", "name": "平台组", "parentId": "p"}]}))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "tags"})

    members = out.structured["items"][0]["directMembers"]
    assert members == [{"kind": "employee", "name": "张三", "account": "zhangsan"}, {"kind": "employee", "name": "李四", "account": None}, {"kind": "department", "path": "研发中心/平台组", "includeSubDepartments": True}]
    assert "E001" not in out.text
    assert employees_route.call_count == 0


async def test_overnight_shift_times_read_as_next_day(mock_api):
    night = {**SHIFT, "id": "s2", "code": "N", "name": "夜班", "segments": [{"index": 0, "start": "22:00:00", "end": "1.06:00:00"}],
             "flexInStart": None, "flexInEnd": None, "lunchStart": "1.01:30:00", "lunchEnd": "1.02:00:00"}
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"items": [night], "totalCount": 1}))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "shifts"})

    assert "班段 22:00–次日 06:00" in out.text and "午休 次日 01:30–次日 02:00" in out.text
    assert "1." not in out.text.split("班段")[1].split("，迟到容忍")[0]


def _a(emp: str, group: str, source, effective="2026-09-01", expiry=None, name=None) -> dict:
    return {"id": f"a-{emp}-{group}-{source}", "employeeId": emp, "employeeName": name or f"员工{emp}", "weComAccount": f"acct-{emp}",
            "attendanceGroupId": group, "source": source, "effectiveDate": effective, "expiryDate": expiry, "ruleId": None}


def _staff(eid: str, *spans: tuple[str | None, str | None], status=0, depts=()) -> dict:
    return {"id": eid, "status": status, "employments": [{"hireDate": h, "leaveDate": l} for h, l in spans or [("2020-01-01", None)]],
            "departments": [{"departmentId": d} for d in depts]}


ACTIVE = [_staff(f"e{i}") for i in range(1, 10)]


def _assignment_world(mock_api, pages, settings=None, employees=None):
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [GROUP, GROUP_B], "totalCount": 2}))
    mock_api.get("/api/attendance/settings").mock(return_value=settings or httpx.Response(200, json={"defaultAttendanceGroupId": None}))
    staff = employees if employees is not None else httpx.Response(200, json={"items": ACTIVE, "totalCount": len(ACTIVE)})
    mock_api.get("/api/attendance/employees").mock(return_value=staff)
    total = sum(len(p) for p in pages)
    return mock_api.get("/api/attendance/assignments").mock(
        side_effect=[httpx.Response(200, json={"items": p, "totalCount": total}) for p in pages] + [httpx.Response(200, json={"items": [], "totalCount": total})])


async def test_assignments_count_people_by_group_and_source_with_the_winning_layer_only(mock_api):
    _assignment_world(mock_api, [[_a("e1", "g1", 4), _a("e2", "g1", "Roster"), _a("e3", "g1", 0, expiry="2026-12-31"),
                                  _a("e4", "g2", 3), _a("e5", "g1", 4), _a("e5", "g2", "Manual", expiry="2026-10-31")]])

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "date": "2026-10-05"})

    s = out.structured
    assert s["outcome"] == "ok" and s["people"] == 5 and s["coveredCount"] == 1
    assert s["groups"] == [{"groupId": "g1", "group": "大小周考勤", "people": 3, "bySource": {"手工分配": 1, "花名册": 2}},
                           {"groupId": "g2", "group": "标准考勤", "people": 2, "bySource": {"手工分配": 1, "标签规则": 1}}]
    assert s["headcount"] == {"employed": 9, "assigned": 5, "unassigned": 4}


async def test_manual_assignments_are_listed_by_expiry_and_deleted_groups_are_skipped(mock_api):
    _assignment_world(mock_api, [[{**_a("e1", "g1", 0, expiry=None), "employeeName": None}, _a("e2", "g1", 0, expiry="2026-12-31"),
                                  _a("e3", "g2", 0, expiry="2026-10-31"), _a("e4", "g1", 4), _a("e9", "gone", 0)]])

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "date": "2026-10-05"})

    assert [m["account"] for m in out.structured["manualAssignments"]] == ["acct-e3", "acct-e2", "acct-e1"]
    assert out.structured["manualAssignments"][0] == {"employeeId": "e3", "name": "员工e3", "account": "acct-e3", "group": "标准考勤", "effectiveDate": "2026-09-01", "expiryDate": "2026-10-31"}
    assert out.structured["people"] == 4 and [g["groupId"] for g in out.structured["groups"]] == ["g1", "g2"]
    assert "None" not in out.text and "acct-e9" not in out.text


async def test_assignments_read_the_given_day_every_page_and_default_to_today(mock_api, monkeypatch):
    route = _assignment_world(mock_api, [[_a("e1", "g1", 4), _a("e2", "g1", 4)], [_a("e3", "g2", 4)]])

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "date": "2026-09-10"})
    assert route.calls[0].request.url.params["ActiveOn"] == "2026-09-10" and route.calls[1].request.url.params["SkipCount"] == "2"
    assert out.structured["people"] == 3

    route.side_effect = None
    route.mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    monkeypatch.setattr(describe_common, "today", lambda: "2026-10-05")
    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments"})
    assert route.calls.last.request.url.params["ActiveOn"] == "2026-10-05" and out.structured["date"] == "2026-10-05"


async def test_no_assignments_is_said_plainly(mock_api):
    _assignment_world(mock_api, [[]])

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "date": "2026-10-05"})

    assert not out.is_error and out.structured["outcome"] == "none" and out.structured["people"] == 0
    assert "没有任何生效的分配" in out.text.split("②")[1].split("③")[0]


async def test_assignments_for_one_group_count_only_people_who_end_up_there(mock_api):
    _assignment_world(mock_api, [[_a("e1", "g1", 4), _a("e5", "g1", 4), _a("e5", "g2", 0), _a("e4", "g2", 3)]])

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "query": "大小周考勤", "date": "2026-10-05"})

    s = out.structured
    assert s["group"] == "大小周考勤" and s["people"] == 1 and s["coveredCount"] == 1
    assert [g["groupId"] for g in s["groups"]] == ["g1"] and s["headcount"] is None and "那天在职" not in out.text

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "query": "不存在的组"})
    assert out.is_error and "不存在的组" in out.text


async def test_expired_token_is_not_swallowed(mock_api):
    _assignment_world(mock_api, [[]])
    mock_api.get("/api/attendance/assignments").mock(side_effect=None, return_value=httpx.Response(401))

    with pytest.raises(Unauthorized):
        await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "date": "2026-10-05"})


def _groups_world(mock_api, group):
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [group], "totalCount": 1}))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"items": [SHIFT], "totalCount": 1}))
    mock_api.get("/api/attendance/holiday-calendars").mock(return_value=httpx.Response(200, json={"items": []}))


async def test_group_overtime_rules_and_cap_read_out_unset_as_unset(mock_api):
    _groups_world(mock_api, GROUP)
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [
        {**GROUP, "monthlyOvertimeCapMinutes": 2160, "generateIssues": True, "overtimeRules": [
            {"category": 0, "compensation": 0, "multiplier": 1.5, "roundingMinutes": 30, "roundingMode": 1, "dailyCapMinutes": 240},
            {"category": "PublicHoliday", "compensation": "CompTime", "multiplier": 3.0, "roundingMinutes": 60, "dailyCapMinutes": None}]},
        {**GROUP_B, "monthlyOvertimeCapMinutes": None, "generateIssues": False, "overtimeRules": []}], "totalCount": 2}))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "groups"})

    g, bare = out.structured["items"]
    assert g["overtimeRules"][0] == {"category": "工作日", "compensation": "加班费", "multiplier": 1.5, "roundingMinutes": 30, "roundingMode": "四舍五入", "dailyCapMinutes": 240, "minimumMinutes": None, "roundingToleranceMinutes": None}
    assert g["overtimeRules"][1]["category"] == "法定节假日" and g["overtimeRules"][1]["compensation"] == "调休"
    assert g["monthlyOvertimeCapMinutes"] == 2160 and g["generateIssues"] is True
    assert bare["overtimeRules"] == [] and bare["monthlyOvertimeCapMinutes"] is None
    assert "单日上限未设" in out.text and "没有加班规则" in out.text and "月加班上限未设" in out.text


@pytest.mark.parametrize("minutes,mode,expected", [(60, "Nearest", "精确到 1 小时（四舍五入）"), (6, "Nearest", "精确到 0.1 小时（四舍五入）"), (30, 2, "精确到半小时（向下）"), (45, 2, "取整 45 分钟（向下）"), (0, None, "不取整")])
async def test_group_overtime_rule_reads_out_rounding_unit_and_mode(mock_api, minutes, mode, expected):
    rule = {"category": 0, "compensation": 0, "multiplier": 1.5, "roundingMinutes": minutes, "roundingMode": mode, "dailyCapMinutes": None}
    _groups_world(mock_api, {**GROUP, "overtimeEnabled": True, "overtimeRules": [rule]})

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "groups"})

    assert expected in out.text
    assert (out.structured["items"][0]["overtimeRules"][0]["roundingMode"] is None) == (minutes == 0)


async def test_group_overtime_rule_reads_out_rounding_tolerance(mock_api):
    rule = {"category": 0, "compensation": 0, "multiplier": 1.5, "roundingMinutes": 60, "roundingMode": 2, "dailyCapMinutes": None, "roundingToleranceMinutes": 5}
    _groups_world(mock_api, {**GROUP, "overtimeEnabled": True, "overtimeRules": [rule]})

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "groups"})

    assert "差 5 分钟以内算满" in out.text
    assert out.structured["items"][0]["overtimeRules"][0]["roundingToleranceMinutes"] == 5


@pytest.mark.parametrize("enabled,expected,absent", [(True, "统计加班工时", "不统计加班"), (False, "不统计加班", "统计加班工时")])
async def test_group_overtime_switch_decides_whether_hours_are_counted(mock_api, enabled, expected, absent):
    _groups_world(mock_api, {**GROUP, "overtimeEnabled": enabled, "overtimeRules": []})

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "groups"})

    assert out.structured["items"][0]["overtimeEnabled"] is enabled
    assert expected in out.text and absent not in out.text


async def test_unassigned_people_fall_to_the_default_group_which_is_not_claimed_empty(mock_api):
    default = httpx.Response(200, json={"defaultAttendanceGroupId": "g2"})
    _assignment_world(mock_api, [[_a("e1", "g1", 4), _a("e2", "g2", 0)]], settings=default)

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "date": "2026-10-05"})
    assert out.structured["headcount"] == {"employed": 9, "assigned": 2, "unassigned": 7} and out.structured["department"] is None
    assert out.structured["defaultGroup"] == "标准考勤" and "默认考勤组「标准考勤」" in out.text.split("③")[1]

    _assignment_world(mock_api, [[_a("e1", "g1", 4)]], settings=default)
    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "query": "标准考勤", "date": "2026-10-05"})
    assert out.structured["outcome"] != "none" and "没有人" not in out.text.split("②")[1].split("③")[0]


async def test_unreadable_settings_and_staff_list_keep_the_counts_and_say_what_is_unknown(mock_api):
    _assignment_world(mock_api, [[_a("e1", "g1", 4), _a("e2", "g1", 0)]], settings=httpx.Response(403), employees=httpx.Response(403))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "date": "2026-10-05"})

    s = out.structured
    assert not out.is_error and s["people"] == 2 and s["defaultGroup"] is None and s["headcount"] is None and s["inactiveCount"] is None
    assert "可能含当天已离职的人" in out.text and "默认考勤组" not in out.text


async def test_assignments_count_only_people_employed_that_day(mock_api):
    staff = [_staff("e1"), _staff("e2", ("2020-01-01", "2026-09-30"), status=1), _staff("e3", ("2020-01-01", None), status=1),
             _staff("e4", (None, None)), _staff("e5", ("2026-10-06", None))]
    rows = [_a("e1", "g1", 4), _a("e2", "g1", 0, expiry="2026-12-31"), _a("e2", "g2", 4), _a("e3", "g2", 3), _a("e4", "g2", 3), _a("e5", "g1", 4)]
    world = lambda: _assignment_world(mock_api, [rows], employees=httpx.Response(200, json={"items": staff, "totalCount": len(staff)}))  # noqa: E731
    world()

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "date": "2026-10-05"})

    s = out.structured
    assert s["people"] == 2 and s["inactiveCount"] == 4 and s["coveredCount"] == 0
    assert s["manualAssignments"] == [] and "acct-e2" not in out.text

    world()
    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "query": "标准考勤", "date": "2026-10-05"})
    assert out.structured["people"] == 1 and out.structured["inactiveCount"] == 2


async def test_every_reader_matches_the_declared_output_schema(mock_api, monkeypatch):
    from .test_describe_config_review import READS, _cal, _calendars, _groups, _policy, _settings
    outputs = []
    _groups_world(mock_api, {**GROUP, "monthlyOvertimeCapMinutes": None, "generateIssues": True, "overtimeRules": []})
    outputs.append(await describe_config.run(HrcApi(BASE), "tok", {"what": "groups"}))
    outputs.append(await describe_config.run(HrcApi(BASE), "tok", {"what": "shifts"}))
    _rules_world(mock_api, [{**RULE, "excludedEmployeeIds": []}])
    outputs.append(await describe_config.run(HrcApi(BASE), "tok", {"what": "rules"}))
    mock_api.get("/api/attendance/employee-tags").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    outputs.append(await describe_config.run(HrcApi(BASE), "tok", {"what": "tags"}))
    _past_date_routes(mock_api, [_row("2026-09-10", "g2", 0)], {"attendanceGroupId": "g2", "assignmentSource": 0})
    mock_api.get("/api/attendance/assignments").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "a1", "employeeId": "e1", "attendanceGroupId": "g2", "source": 0, "effectiveDate": "2026-09-01", "expiryDate": None}], "totalCount": 1}))
    outputs.append(await describe_config.run(HrcApi(BASE), "tok", {"what": "employee", "query": "zhangsan", "date": "2026-09-10"}))
    assert outputs[-1].structured["manual"] == {"effectiveDate": "2026-09-01", "expiryDate": None}
    _assignment_world(mock_api, [[_a("e1", "g1", 0), _a("e2", "g2", 4)]], settings=httpx.Response(200, json={"defaultAttendanceGroupId": "g2"}))
    outputs.append(await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "date": "2026-10-05"}))
    _department_world(mock_api, [_a("e1", "g1", 4)], [_staff("e1", depts=["d2"]), _staff("e2", depts=["d2"])],
                      settings=httpx.Response(200, json={"defaultAttendanceGroupId": "g2"}))
    outputs.append(await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "department": "研发中心/平台组", "date": "2026-10-05"}))
    assert outputs[-1].structured["headcount"]
    monkeypatch.setattr(describe_common, "today", lambda: "2026-10-05")
    _groups(mock_api)
    _settings(mock_api, makeupAcceptanceDays=None)
    _calendars(mock_api, [_cal("DEFAULT", 2026, "国家日历", 3, default=True)])
    mock_api.get("/api/attendance/request-policies").mock(return_value=httpx.Response(200, json={"items": [_policy(0, 2, minimum=60)]}))
    mock_api.get("/api/attendance/import-mappings/leave-types").mock(return_value=httpx.Response(200, json={"map": {"事假": 2}}))
    for what in READS:
        outputs.append(await describe_config.run(HrcApi(BASE), "tok", {"what": what}))

    for out in outputs:
        assert not out.is_error, out.text
        jsonschema.validate(out.structured, describe_config.OUTPUT_SCHEMA)
    assert set(describe_config.INPUT_SCHEMA["properties"]["what"]["enum"]) >= set(READS)


DEPTS = [{"id": "root", "name": "公司", "parentId": None}, {"id": "d1", "name": "研发中心", "parentId": "root"},
         {"id": "d2", "name": "平台组", "parentId": "d1"}, {"id": "d3", "name": "销售部", "parentId": "root"}, {"id": "d4", "name": "平台组", "parentId": "d3"}]


def _department_world(mock_api, rows, staff, settings=None):
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": DEPTS}))
    return _assignment_world(mock_api, [rows], settings=settings, employees=httpx.Response(200, json={"items": staff, "totalCount": len(staff)}))


async def test_assignments_for_a_department_count_who_has_no_assignment_by_current_department(mock_api):
    staff = [_staff("e1", depts=["d2"]), _staff("e2", depts=["d1"]), _staff("e3", ("2020-01-01", "2026-09-30"), status=1, depts=["d1"]),
             _staff("e4", depts=["d3"]), _staff("e5", depts=["d3", "d1"])]
    route = _department_world(mock_api, [_a("e1", "g1", 4), _a("e3", "g1", 4)], staff)

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "department": "研发中心", "date": "2026-10-05"})

    assert route.calls[0].request.url.params["DepartmentId"] == "d1"
    s = out.structured
    assert not out.is_error and s["department"] == "研发中心"
    assert s["headcount"] == {"employed": 3, "assigned": 1, "unassigned": 2}
    assert s["defaultGroup"] is None and "【不指定】" in out.text.split("③")[1]


async def test_ambiguous_department_relays_the_candidates(mock_api):
    _department_world(mock_api, [], [])

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "department": "平台组"})

    assert out.is_error and out.structured["outcome"] == "bad_input"
    assert "研发中心/平台组" in out.text and "销售部/平台组" in out.text


async def test_forbidden_group_or_department_list_names_what_cannot_be_read(mock_api):
    _assignment_world(mock_api, [[]])
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(403))

    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "date": "2026-10-05"})
    assert out.is_error and out.structured["outcome"] == "forbidden" and "没有查看考勤组的权限" in out.text

    _assignment_world(mock_api, [[]])
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(403))
    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "assignments", "department": "研发中心"})
    assert out.is_error and out.structured["outcome"] == "forbidden" and "没有查看部门的权限" in out.text
