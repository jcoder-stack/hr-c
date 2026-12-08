import json
from datetime import date, datetime, timedelta

import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.evidence import _NO_VERDICT_WORDS
from hrc_mcp.knowledge import KnowledgeBase
from hrc_mcp.labels import label
from hrc_mcp.tools import employee_evidence
from ..schema_check import assert_matches_output_schema
from .fixtures import BASE

PERIOD = {"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0}
PREV = {"code": "2026-08", "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "status": 1}
EMPLOYEE = {"id": "e1", "name": "姓名甲", "status": 0, "externalIds": [{"provider": 0, "value": "acc_e1"}],
            "departments": [{"departmentId": "d1", "path": ["公司", "生产部"]}]}
SHIFTS = [{"id": "s1", "name": "白班", "segments": [{"index": 0, "start": "08:00:00", "end": "17:30:00"}]},
          {"id": "s2", "name": "夜班", "segments": [{"index": 0, "start": "20:00:00", "end": "1.08:00:00"}]}]
GROUPS = [{"id": "g1", "name": "组甲"}, {"id": "g2", "name": "组乙"}]


def _at(d: str, t: str) -> str:
    """「次日 08:03」表示 d 的次日，其余落在 d 当天。"""
    if t.startswith("次日 "):
        return f"{(date.fromisoformat(d) + timedelta(days=1)).isoformat()}T{t[3:]}:00"
    return f"{d}T{t}:00"


def pday(d: str, *, kind: int = 0, punches: tuple = ("08:00", "17:30"), flags: int = 0, absent: int = 0,
         planned: tuple = ("08:00", "17:30"), expected: tuple | None = None, shift: str | None = "白班", requests: tuple = ()) -> dict:
    """punches 里的时刻默认落在当天；写成「次日 08:03」表示次日。expected 不给时与 planned 相同（固定班）。"""
    exp = expected or planned
    segments = [] if kind else [{"index": 0, "plannedStartLocal": _at(d, planned[0]), "plannedEndLocal": _at(d, planned[1]),
                                 "expectedStartLocal": _at(d, exp[0]), "expectedEndLocal": _at(d, exp[1])}]
    return {"date": d, "kind": kind, "shiftName": shift if not kind else None, "calculated": True, "calculatedReason": 0,
            "segments": segments, "issueFlags": flags, "lateMinutes": 0, "earlyLeaveMinutes": 0, "absentMinutes": absent,
            "requestDetails": list(requests), "corrections": [], "correctionId": None,
            "punches": [{"id": f"{d}-p{i}", "atLocal": _at(d, t), "source": 0, "kind": 0, "voided": False, "superseded": False} for i, t in enumerate(punches)],
            "assignedGroupName": "组乙", "assignedSource": 0}


def _utc(local_iso: str) -> str:
    return (datetime.fromisoformat(local_iso) - timedelta(hours=8)).isoformat() + "Z"


def punch_list(days: list[dict], extra: tuple = ()) -> list[dict]:
    """原始打卡：逐日视图里归入各天的卡，加上 extra 里不归入任何一天的卡（「2026-09-01 17:30」）。"""
    rows = [{"id": p["id"], "punchTimeUtc": _utc(p["atLocal"]), "source": 0, "kind": 0} for d in days for p in d["punches"]]
    rows += [{"id": f"x{i}", "punchTimeUtc": _utc(t.replace(" ", "T") + ":00"), "source": 0, "kind": 0} for i, t in enumerate(extra)]
    return sorted(rows, key=lambda r: r["punchTimeUtc"])


def view(days: list[dict], mode: int = 0) -> dict:
    return {"period": PERIOD, "isSnapshot": False, "employment": {"status": 0}, "summary": {"weComAccount": "acc_e1", "settlementMode": mode},
            "days": days}


def fact(eid: str, d: str, group: str, punches: int = 2) -> dict:
    return {"employeeId": eid, "weComAccount": f"acc_{eid}", "date": f"{d}T00:00:00", "kind": 0, "attendanceGroupId": group, "punchCount": punches}


def _paged(rows: list[dict]):
    def handler(request):
        skip = int(request.url.params.get("SkipCount", "0"))
        return httpx.Response(200, json={"items": rows if skip == 0 else [], "totalCount": len(rows)})
    return handler


def _mock(mock_api, days: list[dict], *, assignments: list[dict] | None = None, assignment_status: int = 200,
          dept_facts: list[dict] | None = None, prev_facts: list[dict] | None = None,
          unbound: list[dict] | None = None, batches: list[dict] | None = None, mode: int = 0,
          makeups: list[dict] | None = None, makeup_status: int = 200, shifts: list[dict] | None = None,
          employee: dict | None = None, extra_punches: tuple = (), punch_status: int = 200, groups_status: int = 200,
          shifts_status: int = 200, raw_punches: list[dict] | None = None, batches_status: int = 200,
          period_view: dict | None = None, period_view_status: int = 200) -> dict:
    routes = {}
    mock_api.get(f"/api/attendance/periods/{PERIOD['code']}").mock(return_value=httpx.Response(
        period_view_status, json=(period_view or PERIOD) if period_view_status == 200 else {"error": {"code": "Attendance:010399", "message": "周期服务暂时不可用"}}))
    punches = punch_list(days, extra_punches) if raw_punches is None else raw_punches
    routes["punches"] = mock_api.get("/api/attendance/punches").mock(return_value=httpx.Response(
        punch_status, json={"items": punches, "totalCount": len(punches)} if punch_status == 200 else {}))
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [employee or EMPLOYEE], "totalCount": 1}))
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [PREV, PERIOD]}))
    mock_api.get(f"/api/attendance/periods/{PERIOD['code']}/employees/e1").mock(return_value=httpx.Response(200, json=view(days, mode)))
    routes["makeup"] = mock_api.get("/api/attendance/makeup-requests").mock(return_value=httpx.Response(
        makeup_status, json={"items": makeups or [], "totalCount": len(makeups or [])} if makeup_status == 200 else {}))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(
        shifts_status, json={"items": SHIFTS if shifts is None else shifts} if shifts_status == 200 else {}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(
        groups_status, json={"items": GROUPS} if groups_status == 200 else {}))
    mock_api.get("/api/attendance/schedules").mock(return_value=httpx.Response(200, json={"items": []}))
    if assignment_status == 200:
        routes["assignments"] = mock_api.get("/api/attendance/assignments").mock(side_effect=_paged(assignments or []))
    else:
        routes["assignments"] = mock_api.get("/api/attendance/assignments").mock(return_value=httpx.Response(assignment_status, json={}))
    routes["facts"] = mock_api.get(f"/api/attendance/periods/{PERIOD['code']}/day-facts").mock(side_effect=_paged(dept_facts or []))
    routes["prev"] = mock_api.get(f"/api/attendance/periods/{PREV['code']}/day-facts").mock(side_effect=_paged(prev_facts or []))
    mock_api.get("/api/attendance/wecom-accounts").mock(return_value=httpx.Response(200, json={"items": unbound or [], "totalCount": len(unbound or [])}))
    mock_api.get("/api/attendance/imports").mock(return_value=httpx.Response(
        batches_status, json={"items": batches or []} if batches_status == 200 else {}))
    return routes


async def _run(today: date = date(2026, 10, 5), sections: list[str] | None = None, **extra):
    args = {"employee": "acc_e1", "period": "2026-09"} | ({} if sections is None else {"sections": sections}) | extra
    return await employee_evidence.run(HrcApi(BASE), "tok", args, today=today)


# 挂在白班却上夜班：每个自然日早上收夜班的下班卡、晚上打下一个夜班的上班卡
NIGHT_WORKER = ("2026-09-01 08:02", "2026-09-01 20:01", "2026-09-02 08:03")


async def test_nearest_and_overnight_shift_compared_only_on_scheduled_workdays(mock_api):
    days = [pday("2026-09-01", punches=()),
            pday("2026-09-02"),
            {**pday("2026-09-03"), "segments": []},
            pday("2026-09-05", kind=1, punches=("20:01", "次日 08:03"))]
    _mock(mock_api, days, extra_punches=NIGHT_WORKER)
    out = await _run(sections=["days"])
    day = out.structured["days"][0]
    assert day["shift"] == "白班"
    # 白天班次只按自然日比，白班本身最贴近；夜班只在跨夜窗口里另比，单列
    assert day["nearestShift"] == {"shiftName": "白班", "diffMinutes": 2 + 151}
    assert day["overnightMatch"] == {"shiftName": "夜班", "diffMinutes": 4}
    assert day["scheduledShiftDiff"] == 2 + 151
    # 休息日与没排应到应走的工作日不比；所排班次本身最贴近的那天也不算不同
    assert out.structured["profile"]["shiftComparison"] == {"comparedDays": 2, "plannedBaselineDays": 0, "nearerShiftDates": [],
                                                            "overnightNearerDates": ["2026-09-01"], "notComparedDays": 0}
    for skipped in out.structured["days"][2:]:
        assert not {"comparedAgainst", "nearestShift", "overnightMatch", "scheduledShiftDiff"} & set(skipped)


# 排了夜班却白天上班：17:30 下班卡落在任何一天的打卡窗口外，夜班窗口把当天下午与次日上午的卡拼进同一天
DAY_WORKER = ("2026-09-01 07:42", "2026-09-01 11:42", "2026-09-01 13:00", "2026-09-01 17:30", "2026-09-02 13:00", "2026-09-02 17:30")


def _night_day() -> dict:
    return pday("2026-09-01", shift="夜班", planned=("20:00", "次日 08:00"), punches=("次日 07:43", "次日 11:41"), flags=16, absent=360)


async def test_each_shift_compared_on_its_own_window_and_the_rest_marked_unattributed(mock_api):
    routes = _mock(mock_api, [_night_day()], extra_punches=DAY_WORKER)
    out = await _run()
    day = out.structured["days"][0]
    assert [p["at"] for p in day["unattributedPunches"]] == ["07:42", "11:42", "13:00", "17:30"]
    params = routes["punches"].calls.last.request.url.params
    # 夜班的下班卡落在次日，周期最后一天的窗口要多取一天
    assert (params["EmployeeId"], params["From"], params["To"]) == ("e1", "2026-09-01", "2026-10-01")
    # 夜班按当天 12:00 到次日 12:00 收卡：13:00 与次日 11:41；白班按自然日：07:42 与 17:30
    assert day["scheduledShiftDiff"] == 420 + 221
    assert day["nearestShift"] == {"shiftName": "白班", "diffMinutes": 18}
    # 所排班次本身跨零点，不再另比夜班
    assert "overnightMatch" not in day
    profile = out.structured["profile"]
    # 首末卡分布只看归入这天的卡：次日 07:43 与 11:41
    assert (profile["firstPunch"]["clock"]["median"], profile["lastPunch"]["clock"]["median"]) == ("次日 07:43", "次日 11:41")


async def test_forbidden_blocks_marked_unavailable_and_the_rest_returned(mock_api):
    _mock(mock_api, [pday("2026-09-01")], punch_status=403, assignment_status=403, dept_facts=[fact("e1", "2026-09-01", "g2")])
    out = await _run(sections=["days"])
    assert not out.is_error
    day = out.structured["days"][0]
    # 全部打卡没取到时退回归入各天的卡
    assert day["unattributedPunches"] is None and day["scheduledShiftDiff"] == 0
    assert out.structured["unavailable"]["days.unattributedPunches"] == "没有查看打卡的权限"
    assert out.structured["unavailable"]["assignments"] == "没有查看分配的权限"
    assert out.structured["assignments"] is None and out.structured["peers"]["own"] == "组乙"
    assert "没取到" in out.text and "Attendance:" not in out.text


async def test_profile_rest_day_punches_paired_with_workday_absence(mock_api):
    days = [pday("2026-09-07", punches=(), flags=16, absent=480), pday("2026-09-12", kind=1, punches=("08:00", "17:00")),
            pday("2026-09-14"), pday("2026-09-19", kind=1, punches=())]
    _mock(mock_api, days)
    profile = (await _run()).structured["profile"]
    assert profile["restDayPunchDates"] == ["2026-09-12"]
    assert profile["pairedWeeks"] == [{"weekStart": "2026-09-07", "restDayPunchDates": ["2026-09-12"], "workdayAbsentDates": ["2026-09-07"]}]


async def test_assignments_with_source_and_first_issue_date(mock_api):
    assignments = [
        {"attendanceGroupId": "g1", "source": 4, "effectiveDate": "2026-01-01", "expiryDate": "2026-05-31"},
        {"attendanceGroupId": "g1", "source": 4, "effectiveDate": "2026-06-01", "expiryDate": "2026-09-14"},
        {"attendanceGroupId": "g2", "source": 0, "effectiveDate": "2026-09-15", "expiryDate": "2026-12-31"},
    ]
    days = [pday("2026-09-14"), pday("2026-09-15", punches=(), flags=16, absent=480)]
    routes = _mock(mock_api, days, assignments=assignments)
    out = await _run()
    assert out.structured["assignments"] == [
        {"group": "组甲", "source": "花名册", "effectiveDate": "2026-06-01", "expiryDate": "2026-09-14"},
        {"group": "组乙", "source": "手工分配", "effectiveDate": "2026-09-15", "expiryDate": "2026-12-31"},
    ]
    assert out.structured["firstIssueDate"] == "2026-09-15"
    params = routes["assignments"].calls.last.request.url.params
    assert params.get("EmployeeId") == "e1" and "ActiveOn" not in params


async def test_peers_same_department_without_children_and_never_the_group_id(mock_api):
    facts = [fact(p, d, "g1") for p in ("p1", "p2", "p3", "p4") for d in ("2026-09-01", "2026-09-02")]
    facts += [fact("e1", "2026-09-01", "g2"), fact("e1", "2026-09-02", "g2")]
    routes = _mock(mock_api, [pday("2026-09-01")], dept_facts=facts)
    peers = (await _run()).structured["peers"]
    assert peers["groups"] == {"组甲": 4, "组乙": 1}
    assert peers["own"] == "组乙"
    params = routes["facts"].calls.last.request.url.params
    assert params.get("IncludeSubDepartments") == "false" and params.get("DepartmentId") == "d1"
    # 组名没取到：文字里不露 Id，结构化数据可以留 Id 供模型对上别的工具
    gid = "3a1f0c2e-0000-4000-8000-00000000abcd"
    _mock(mock_api, [pday("2026-09-01")], dept_facts=[fact(p, "2026-09-01", gid) for p in ("p1", "p2", "e1")], groups_status=500)
    out = await _run()
    assert gid not in out.text and "组名没取到" in out.text
    assert out.structured["peers"]["groups"] == {gid: 3}


def _roster(day: str) -> list[dict]:
    return [{"id": "b1", "kind": 9, "fileName": "x.xlsx", "creationTime": f"{day}T02:00:00Z"}]


LEAVER = {**EMPLOYEE, "employments": [{"hireDate": "2026-01-05", "leaveDate": "2026-09-10"}]}


async def test_silence_unbound_same_name_and_latest_roster(mock_api):
    unbound = [{"account": "acc_new", "seenNames": ["姓名甲"], "status": 0}, {"account": "acc_other", "seenNames": ["姓名乙"], "status": 0}]
    days = [pday("2026-09-01", punches=(), flags=16, absent=480), pday("2026-09-02", punches=(), flags=16, absent=480)]
    routes = _mock(mock_api, days, prev_facts=[fact("e1", "2026-08-20", "g2"), fact("e1", "2026-08-25", "g2", punches=0)],
                   unbound=unbound, batches=_roster("2026-09-03"), employee=LEAVER)
    out = await _run()
    silence = out.structured["silence"]
    assert (silence["lastPunchDate"], silence["lastPunchFrom"]) == ("2026-08-20", "previous")
    assert routes["prev"].calls.last.request.url.params.get_list("EmployeeIds") == ["e1"]
    assert silence["sameNameUnbound"] == ["acc_new"]
    assert silence["accountBound"] is True
    assert silence["rosterImport"] == {"date": "2026-09-03", "kind": "HR 花名册"}
    assert silence["employment"] == [{"hireDate": "2026-01-05", "leaveDate": "2026-09-10"}]
    assert silence["inLatestRoster"] is True
    assert_matches_output_schema(employee_evidence.SPEC, out)


async def test_silence_roster_membership_outside_or_unknown(mock_api):
    _mock(mock_api, [pday("2026-09-01")], employee=LEAVER, batches=_roster("2026-09-20"))
    assert (await _run()).structured["silence"]["inLatestRoster"] is False
    _mock(mock_api, [pday("2026-09-01")], batches_status=500)
    out = await _run()
    assert out.structured["silence"]["inLatestRoster"] is None and "花名册情况没取到" in out.text


async def test_related_gives_hr_fields_and_only_dates_inside_the_period(mock_api, knowledge_dir):
    base = {"metric": "AbsentMinutes", "category": "B", "status": "生效", "authority": "ours", "direction": "系统低", "claim": "企微按整天", "ours": "按分钟", "basis": "b", "example": "e", "caveat": "c"}
    employee_evidence.KNOWLEDGE = KnowledgeBase(
        entries=[{**base, "id": "R9"}, {**base, "id": "R10", "dates": "2026-09-07"}, {**base, "id": "R11", "dates": "2026-06-20"}],
        metric_names={}, metrics=set(), shared={}, parse_dates=KnowledgeBase.load(knowledge_dir).parse_dates)
    try:
        days = [pday("2026-09-01", punches=()), pday("2026-09-07", punches=(), flags=16, absent=480)]
        _mock(mock_api, days, dept_facts=[fact("e1", "2026-09-01", "g2")], extra_punches=NIGHT_WORKER)
        out = await _run()
    finally:
        employee_evidence.KNOWLEDGE = None
    assert [e["id"] for e in out.structured["related"]] == ["R9", "R10"]
    assert all(set(e) == {"id", "metric", "category", "status", "authority", "direction", "claim", "ours"} for e in out.structured["related"])
    assert_matches_output_schema(employee_evidence.SPEC, out)


async def test_no_verdict_words(mock_api):
    employee_evidence.KNOWLEDGE = KnowledgeBase(
        entries=[{"id": "R9", "metric": "AbsentMinutes", "category": "B", "status": "生效", "claim": "企微按整天", "ours": "按分钟", "basis": "b", "caveat": ""}],
        metric_names={}, metrics=set(), shared={})
    try:
        days = [pday("2026-09-01", punches=()), pday("2026-09-07", punches=(), flags=16, absent=480),
                pday("2026-09-12", kind=1, punches=("08:00", "17:00"))]
        _mock(mock_api, days, dept_facts=[fact("e1", "2026-09-01", "g2")], extra_punches=NIGHT_WORKER)
        out = await _run()
    finally:
        employee_evidence.KNOWLEDGE = None
    assert out.structured["related"][0]["id"] == "R9"
    assert "R9" not in out.text
    assert "推测" in out.text
    for word in _NO_VERDICT_WORDS:
        assert word not in out.text and word not in str(out.structured)


async def test_punch_spread_skips_single_punch_days_and_voided_punches(mock_api):
    day = pday("2026-09-01", punches=("08:00", "10:00", "17:00", "17:45"))
    day["punches"][0]["voided"] = True
    day["punches"][3]["superseded"] = True
    # 只有一次卡的那天分不清是上班卡还是下班卡，不进分布
    _mock(mock_api, [day, pday("2026-09-02", punches=("10:00",))])
    profile = (await _run()).structured["profile"]
    assert (profile["firstPunch"]["clock"]["median"], profile["lastPunch"]["clock"]["median"]) == ("10:00", "17:00")
    assert profile["firstPunch"]["clock"]["n"] == 1 and profile["lastPunch"]["clock"]["n"] == 1


async def test_manual_settlement_has_no_day_results_and_no_look_back(mock_api):
    routes = _mock(mock_api, [], mode=1, prev_facts=[fact("e1", "2026-08-20", "g2")])
    out = await _run()
    assert (out.structured["settlementMode"], out.structured["daysCalculated"]) == ("人工核算", False)
    assert out.structured["silence"]["lastPunchFrom"] == "skipped" and out.structured["silence"]["lastPunchDate"] is None
    assert not routes["prev"].called
    assert "人工核算" in out.text and "没有打卡" not in out.text and "工作日 0 天" not in out.text
    profile = out.structured["profile"]
    assert profile["firstPunch"] == {"clock": None, "offsetFromExpected": None} and profile["lastPunch"] == {"clock": None, "offsetFromExpected": None}
    assert not out.is_error and out.structured["daysOmitted"] is None and out.structured["days"] == []
    assert_matches_output_schema(employee_evidence.SPEC, out)


async def test_requests_makeups_and_adjusted_requests_attached_by_date(mock_api):
    makeups = [{"employeeId": "e1", "status": 2, "date": "2026-09-01", "slotText": "上班卡", "punchTimeUtc": "2026-09-01T00:00:00Z"},
               {"employeeId": "e1", "status": 3, "date": "2026-09-02", "slotText": "下班卡", "punchTimeUtc": None}]
    outing = {"kind": 1, "leaveType": None, "status": 0, "dateFrom": "2026-09-04", "dateTo": "2026-09-04", "statedText": "4小时",
              "granularity": 0, "startLocal": "2026-09-04T08:00:00Z", "endLocal": "2026-09-04T12:00:00Z", "startPart": None, "endPart": None,
              "dayStartLocal": None, "dayEndLocal": None, "effectiveMinutes": 240}
    leave = {"kind": 0, "leaveType": 1, "status": 2, "dateFrom": "2026-09-05", "dateTo": "2026-09-05", "statedText": "0.5天",
             "granularity": 1, "startLocal": None, "endLocal": None, "startPart": 1, "endPart": 1,
             "dayStartLocal": "2026-09-05T13:30:00Z", "dayEndLocal": "2026-09-05T17:30:00Z", "effectiveMinutes": None}
    padded = {"requestId": "r1", "kind": 0, "leaveType": 2, "rawMinutes": 30, "effectiveMinutes": 60, "effectiveDays": 0.125,
              "adjustment": {"reasons": [1], "minimumMinutes": 60, "roundingMinutes": None, "roundingMode": None}}
    fragmented = {"requestId": "r2", "kind": 0, "leaveType": 2, "rawMinutes": 67, "effectiveMinutes": 67, "effectiveDays": 0.14,
                  "adjustment": {"reasons": [6], "minimumMinutes": None, "roundingMinutes": None, "roundingMode": None, "startLocal": "16:50", "endLocal": "18:00"}}
    days = [pday("2026-09-01", punches=("17:30",), flags=4), pday("2026-09-02"),
            {**pday("2026-09-03"), "appliedRequests": [padded]},
            pday("2026-09-04", punches=("17:30",), flags=4, requests=(outing,)), pday("2026-09-05", punches=("08:00",), flags=8, requests=(leave,)),
            {**pday("2026-09-06"), "appliedRequests": [fragmented]}]
    routes = _mock(mock_api, days, makeups=makeups)
    out = await _run(sections=["days"])
    rows = out.structured["days"]
    # 补卡单据各种状态都挂上，查询不按状态过滤
    assert rows[0]["requests"] == [{"kind": "补卡", "status": "审批中", "dateFrom": "2026-09-01", "dateTo": "2026-09-01", "slot": "上班卡", "punchTime": "08:00"}]
    assert rows[1]["requests"][0]["status"] == "已驳回"
    params = routes["makeup"].calls.last.request.url.params
    assert params.get("EmployeeId") == "e1" and "Status" not in params
    first, second = rows[3]["requests"][0], rows[4]["requests"][0]
    assert {k: first.get(k) for k in ("granularity", "startLocal", "endLocal", "effectiveMinutes")} == {
        "granularity": "按时刻", "startLocal": "2026-09-04 08:00", "endLocal": "2026-09-04 12:00", "effectiveMinutes": 240}
    assert {k: second.get(k) for k in ("granularity", "startPart", "endPart", "dayStartLocal", "dayEndLocal", "effectiveMinutes")} == {
        "granularity": "按半天", "startPart": "下午", "endPart": "下午", "dayStartLocal": "13:30", "dayEndLocal": "17:30", "effectiveMinutes": None}
    # 起步取整的原因由后端给；只因时刻零碎的单据按实际计入，单列标出
    assert rows[2]["adjustedRequests"] == [{"kind": "事假", "rawMinutes": 30, "effectiveMinutes": 60, "reason": "事假起步 1 小时"}]
    assert rows[5]["adjustedRequests"][0]["fragmentedOnly"] is True
    assert "adjustedRequests" not in rows[1]
    assert_matches_output_schema(employee_evidence.SPEC, out)


FLEX = {"id": "s3", "name": "弹性", "type": 1, "segments": []}


async def test_flex_day_compared_against_planned_times(mock_api):
    # 弹性班没有固定班段：所排一侧用当天应到应走，候选班次按定义；挂在白天弹性组却按夜班打卡要看得出来
    _mock(mock_api, [pday("2026-09-01", shift="弹性", planned=("08:00", "18:30"), punches=())], shifts=[*SHIFTS, FLEX], extra_punches=NIGHT_WORKER)
    out = await _run()
    day = out.structured["days"][0]
    assert day["comparedAgainst"] == "planned" and day["scheduledShiftDiff"] == day["plannedDiff"] == 2 + 91
    assert "nearestShift" not in day and day["overnightMatch"] == {"shiftName": "夜班", "diffMinutes": 4}
    assert out.structured["profile"]["shiftComparison"] == {"comparedDays": 1, "plannedBaselineDays": 1, "nearerShiftDates": [],
                                                            "overnightNearerDates": ["2026-09-01"], "notComparedDays": 0}
    # 按当天应到应走比的天，所排一侧没有班次定义可言
    assert "所排班次差" not in out.text


async def test_flex_day_measured_from_the_day_expected_times(mock_api):
    # 弹性 08:00–09:00 到：08:52 到岗，当天应到应走是 08:52–18:22，不是区间起点 08:00
    days = [pday("2026-09-01", shift="弹性", planned=("08:00", "18:30"), expected=("08:52", "18:22"), punches=("08:52", "18:37"))]
    _mock(mock_api, days, shifts=[*SHIFTS, FLEX])
    out = await _run(sections=["days"])
    day = out.structured["days"][0]
    assert (day["expectedStart"], day["expectedEnd"]) == ("08:52", "18:22")
    assert day["plannedDiff"] == 15 and day["scheduledShiftDiff"] == 15
    profile = out.structured["profile"]
    assert profile["firstPunch"]["offsetFromExpected"]["median"] == 0
    assert "当天应到" in profile["offsetNote"] and "1 天" in profile["offsetNote"]


async def test_scheduled_shift_compared_by_definition_not_day_plan(mock_api):
    # 当天应到应走与班次定义不同（如临时改了时刻），所排班次仍按定义比，与候选班次同一把尺子
    _mock(mock_api, [pday("2026-09-01", planned=("09:00", "18:30"), punches=("08:00", "17:30"))])
    day = (await _run(sections=["days"])).structured["days"][0]
    assert (day["scheduledShiftDiff"], day["plannedDiff"], day["comparedAgainst"]) == (0, 120, "shift")
    assert day["nearestShift"] == {"shiftName": "白班", "diffMinutes": 0}


FREE = {"id": "s4", "name": "自由打卡", "type": 2, "segments": []}


async def test_free_clock_days_left_out_of_offsets_and_none_when_shifts_fail(mock_api):
    # 自由打卡当天的应到应走是零点到次日零点，不是到岗时刻
    days = [pday("2026-09-01", shift="自由打卡", planned=("00:00", "00:00"), punches=("08:52", "21:15")),
            pday("2026-09-02", punches=("08:10", "17:30"))]
    _mock(mock_api, days, shifts=[*SHIFTS, FREE])
    out = await _run(sections=["days"])
    profile = out.structured["profile"]
    assert profile["firstPunch"]["clock"]["n"] == 2
    assert profile["firstPunch"]["offsetFromExpected"] == {"median": 10, "q1": 10, "q3": 10, "n": 1}
    assert profile["plannedStarts"] == {"08:00": 1}
    assert "自由打卡" in profile["offsetNote"] and "1 天" in profile["offsetNote"]
    assert "plannedDiff" not in out.structured["days"][0]
    assert profile["shiftComparison"]["notComparedDays"] == 1 and "comparedAgainst" not in out.structured["days"][0]
    # 班次列表没取到就分不出自由打卡的天，带着它们算出来的偏移会把零点当成应到
    _mock(mock_api, days, shifts_status=500)
    out = await _run()
    profile = out.structured["profile"]
    assert profile["firstPunch"]["offsetFromExpected"] is None and profile["lastPunch"]["offsetFromExpected"] is None
    assert profile["firstPunch"]["clock"]["n"] == 2
    assert "班次列表没取到" in out.structured["unavailable"]["profile.offsetFromExpected"]
    assert "偏移没算" in out.text


async def test_profile_uses_attributed_punches(mock_api):
    # 白班组里上夜班：每天归入 08:0x、19:4x、次日 02:1x、次日 03:1x；自然日里还有前一晚的 02:1x 卡
    days = [pday(f"2026-09-0{i}", punches=(f"08:0{i + 1}", f"19:4{i}", f"次日 02:1{i}", f"次日 03:1{i + 1}")) for i in range(1, 6)]
    _mock(mock_api, days, extra_punches=("2026-09-01 02:14",))
    out = await _run()
    profile = out.structured["profile"]
    assert profile["firstPunch"]["clock"] == {"median": "08:04", "q1": "08:03", "q3": "08:05", "n": 5}
    assert profile["lastPunch"]["clock"] == {"median": "次日 03:14", "q1": "次日 03:13", "q3": "次日 03:15", "n": 5}
    # 次日凌晨的末卡按日期算：次日 03:14 比当天应走 17:30 晚 9 小时 44 分，不折进 24 小时环
    assert profile["lastPunch"]["offsetFromExpected"]["median"] == 584
    assert profile["firstPunch"]["offsetFromExpected"]["median"] == 4
    # 不归入任何一天的卡仍只记在自然日上，比班次的结果不动
    assert [p["at"] for p in out.structured["days"][0]["unattributedPunches"]] == ["02:14"]
    assert all("unattributedPunches" not in d for d in out.structured["days"][1:])


async def test_punch_rows_carry_their_source(mock_api):
    day = pday("2026-09-01", punches=("08:00", "17:30"))
    day["punches"][0].update(source=1)
    day["punches"][1].update(weComMark=2)
    raw = [{"id": p["id"], "punchTimeUtc": _utc(p["atLocal"]), "source": p["source"], "kind": 0} for p in day["punches"]]
    raw.append({"id": "x0", "punchTimeUtc": _utc("2026-09-01T21:00:00"), "source": 2, "kind": 0})
    _mock(mock_api, [day], raw_punches=raw)
    row = (await _run()).structured["days"][0]
    assert [(p["source"], p.get("wecomMark")) for p in row["punches"]] == [("补卡生成", None), ("企微", "管理员校准")]
    assert row["unattributedPunches"] == [{"at": "21:00", "source": "HR 补录"}]


async def test_boundary_shows_punches_outside_the_registered_dates(mock_api):
    # 登记 9/03 离职，最后一次归入的卡在 9/02，9/03 旷工；9/05 还有一张没归入任何一天的卡
    days = [pday("2026-09-01"), pday("2026-09-02"), pday("2026-09-03", punches=(), flags=16, absent=480)]
    employee = {**EMPLOYEE, "employments": [{"hireDate": "2020-01-01", "leaveDate": "2026-09-03"}]}
    _mock(mock_api, days, employee=employee, extra_punches=("2026-09-05 08:01",))
    out = await _run()
    assert out.structured["boundary"] == [{"side": "leave", "registeredDate": "2026-09-03", "punchDate": "2026-09-02", "gapFrom": "2026-09-03", "gapTo": "2026-09-03",
                                           "gapDays": 1, "issueDaysInGap": 1, "coveredDaysInGap": 0, "punchDatesOutside": ["2026-09-05"]}]
    assert_matches_output_schema(employee_evidence.SPEC, out)


async def test_boundary_night_shift_and_not_yet_calculated_days(mock_api):
    # 离职日 9/02 上夜班，次日 06:00 的下班卡归入 9/02，不算离职日之后的卡
    days = [pday("2026-09-01"), pday("2026-09-02", shift="夜班", planned=("20:00", "次日 08:00"), punches=("20:00", "次日 06:00")),
            {**pday("2026-09-03", punches=()), "calculated": True}]
    _mock(mock_api, days, employee={**EMPLOYEE, "employments": [{"hireDate": "2020-01-01", "leaveDate": "2026-09-02"}]})
    side = (await _run()).structured["boundary"][0]
    assert (side["punchDate"], side["gapDays"], side["punchDatesOutside"]) == ("2026-09-02", 0, [])
    # 逐日视图里 9/04 以后还没核算；登记 9/20 离职的一侧还没到日子，不出
    days = [pday(f"2026-09-0{d}") for d in (1, 2, 3)] + [{**pday("2026-09-04", punches=()), "calculated": False}]
    _mock(mock_api, days, employee={**EMPLOYEE, "employments": [{"hireDate": "2020-01-01", "leaveDate": "2026-09-20"}]})
    assert (await _run()).structured["boundary"] == []


_SKIPPED_LEAVE_VIEW = {**PERIOD,
                       "importCoverage": [{"kind": "Punch", "coveredFrom": "2026-09-01", "coveredThrough": "2026-09-30", "lastBatchId": "b1", "skippedNotInRoster": 0},
                                          {"kind": "Leave", "coveredFrom": "2026-09-01", "coveredThrough": "2026-09-30", "lastBatchId": "b2", "skippedNotInRoster": 4}]}


async def test_evidence_carries_data_completeness(mock_api):
    _mock(mock_api, [pday("2026-09-01")], period_view=_SKIPPED_LEAVE_VIEW)
    out = await _run()
    dc = out.structured["dataCompleteness"]
    hints = {c["kind"]: c["hints"] for c in dc["importCoverage"]}
    assert hints["打卡"] == [] and len(hints["请假"]) == 1 and "4 行" in hints["请假"][0]
    # 齐备度是全公司的，不是此人的：文字里说清楚范围
    assert "本周期全公司的数据齐备度" in out.text
    assert_matches_output_schema(employee_evidence.SPEC, out)


async def test_evidence_completeness_in_progress_or_unavailable(mock_api):
    view_ = {**PERIOD,
             "importCoverage": [{"kind": "Punch", "coveredFrom": "2026-09-01", "coveredThrough": "2026-09-14", "lastBatchId": "b1", "skippedNotInRoster": 0},
                                {"kind": "Leave", "coveredFrom": "2026-09-01", "coveredThrough": "2026-09-10", "lastBatchId": "b2", "skippedNotInRoster": 0}]}
    _mock(mock_api, [pday("2026-09-01")], period_view=view_)
    out = await _run(today=date(2026, 9, 15))
    # 周期没过完，覆盖不到月底不算缺口
    assert out.structured["dataCompleteness"]["inProgress"] is True
    assert "没覆盖整个周期" not in out.text
    _mock(mock_api, [pday("2026-09-01", flags=16, absent=480, punches=())], period_view_status=500)
    out = await _run()
    assert not out.is_error
    assert out.structured["dataCompleteness"] is None
    assert out.structured["days"][0]["date"] == "2026-09-01" and out.structured["silence"] is not None
    assert "本周期全公司的数据齐备度没取到" in out.text and "Attendance:" not in out.text
    assert_matches_output_schema(employee_evidence.SPEC, out)


def _september(abnormal: tuple[int, ...] = ()) -> list[dict]:
    """2026-09 整月：周末休息日不打卡，abnormal 里的日子整天旷工，其余工作日按白班正常打卡。"""
    days = []
    for n in range(1, 31):
        d = f"2026-09-{n:02d}"
        if date.fromisoformat(d).weekday() >= 5:
            days.append(pday(d, kind=1, punches=()))
        elif n in abnormal:
            days.append(pday(d, punches=(), flags=16, absent=480))
        else:
            days.append(pday(d))
    return days


_ABNORMAL = (1, 8, 15, 22, 29)


async def test_evidence_days_overview_by_default_and_all_days_when_named(mock_api):
    _mock(mock_api, _september(_ABNORMAL))
    out = await _run()
    full = await _run(sections=["days"])
    assert [d["date"] for d in out.structured["days"]] == [f"2026-09-{n:02d}" for n in _ABNORMAL]
    assert out.structured["daysOmitted"] == {"count": 25, "kinds": {label("day_kind", 0): 17, label("day_kind", 1): 8}}
    assert out.structured["detail"] is False and out.structured["truncated"] == {}
    # 汇总按全部天算，不随概览缩水
    assert out.structured["profile"] == full.structured["profile"]
    assert out.structured["firstIssueDate"] == full.structured["firstIssueDate"] == "2026-09-01"
    assert_matches_output_schema(employee_evidence.SPEC, out)
    # 点名 days 给全部 30 天
    assert len(full.structured["days"]) == 30
    assert full.structured["daysOmitted"] is None and full.structured["detail"] is True
    assert_matches_output_schema(employee_evidence.SPEC, full)


async def test_evidence_no_notable_days_for_an_unbound_employee(mock_api):
    _mock(mock_api, _september(), employee={**EMPLOYEE, "externalIds": []})
    out = await _run()
    assert out.structured["days"] == []
    assert out.structured["daysOmitted"]["count"] == 30
    assert "没有需要看的天" in out.text
    # 没绑企微账号的人只按姓名称呼
    employee = out.structured["employee"]
    assert employee["name"] == "姓名甲" and employee["account"] is None and employee["accountBound"] is False
    assert_matches_output_schema(employee_evidence.SPEC, out)


def _budget_knowledge() -> KnowledgeBase:
    # 条目长度取真实知识库里偏长的一档：企微说法约 70 字、我们怎么算约 200 字
    metrics = ("AbsentMinutes", "LateMinutes", "EarlyLeaveMinutes", "DayStatus", "ScheduledDays")
    entries = [{"id": f"R{i}", "metric": metrics[i % len(metrics)], "category": "B", "status": "生效", "authority": "ours", "direction": "系统低",
                "claim": "企微" + "按整天折算旷工并且只看首末卡" * 5, "ours": "我们" + "按分钟累计并且逐段比对应到应走" * 13, "basis": "b", "example": "e", "caveat": "c"}
               for i in range(1, 22)]
    return KnowledgeBase(entries=entries, metric_names={}, metrics=set(), shared={})


def _budget(out) -> int:
    return len(out.text) + len(json.dumps(out.structured, ensure_ascii=False))


def _next_step(out) -> str:
    return out.text.split("\n④ 下一步 ")[1]


async def test_evidence_fits_budget(mock_api):
    # 最坏情况：30 天天天有异常，每天四次卡、一张外出一张审批中的请假，同部门用过别的班次，21 条相关差异
    four = {"id": "s5", "name": "四段", "type": 0, "segments": [{"index": 0, "start": "08:00:00", "end": "11:40:00"}, {"index": 1, "start": "13:10:00", "end": "17:30:00"}]}

    def requests(d: str) -> tuple:
        outing = {"kind": 1, "leaveType": None, "status": 0, "dateFrom": d, "dateTo": d, "statedText": "外出 2 小时去客户现场处理设备问题",
                  "granularity": 0, "startLocal": f"{d}T09:00:00Z", "endLocal": f"{d}T11:00:00Z", "effectiveMinutes": 120}
        leave = {"kind": 0, "leaveType": 1, "status": 2, "dateFrom": d, "dateTo": d, "statedText": "下午半天年假",
                 "granularity": 1, "startPart": 1, "endPart": 1, "dayStartLocal": f"{d}T13:10:00Z", "dayEndLocal": f"{d}T17:30:00Z"}
        return outing, leave
    days = [{**pday(f"2026-09-{n:02d}", punches=("08:21", "11:40", "13:10", "17:12"), flags=1 | 2 | 16, absent=60, requests=requests(f"2026-09-{n:02d}")),
             "lateMinutes": 21, "earlyLeaveMinutes": 18} for n in range(1, 31)]
    employee_evidence.KNOWLEDGE = _budget_knowledge()
    try:
        _mock(mock_api, days, shifts=[*SHIFTS, four], dept_facts=[{**fact("p1", "2026-09-01", "g1"), "shiftId": "s5"}])
        out = await _run()
        full = await _run(sections=["days"])
        ten = await _run(sections=["days"], date_from="2026-09-11", date_to="2026-09-20")
    finally:
        employee_evidence.KNOWLEDGE = None
    assert len(out.structured["related"]) == 21
    # 天天值得看时概览也放不下全部天：结构化只给前几天，其余写明另有几天
    assert [d["date"] for d in out.structured["days"]] == [f"2026-09-{n:02d}" for n in range(1, len(out.structured["days"]) + 1)]
    assert len(out.structured["days"]) + out.structured["truncated"]["days"] == 30
    assert out.structured["daysOmitted"] == {"count": 0, "kinds": {}}
    assert _budget(out) < 25000
    # 点名全部天也守预算：放不下的截掉并写明，提示从没给的第一天接着取
    assert full.structured["truncated"]["days"] == 30 - len(full.structured["days"]) > 0
    next_day = f"2026-09-{len(full.structured['days']) + 1:02d}"
    assert _budget(full) < 25000 and f"date_from={next_day}" in _next_step(full)
    # 缩小到 10 天就能全给
    assert [d["date"] for d in ten.structured["days"]] == [f"2026-09-{n}" for n in range(11, 21)]
    assert ten.structured["truncated"] == {} and _budget(ten) < 25000
    assert ten.structured["profile"] == full.structured["profile"]
    assert_matches_output_schema(employee_evidence.SPEC, full)
    assert_matches_output_schema(employee_evidence.SPEC, out)


async def test_evidence_day_rows_omit_empty_keys(mock_api):
    _mock(mock_api, [pday("2026-09-01")])
    row = (await _run(sections=["days"])).structured["days"][0]
    assert row["punches"] == [{"at": "2026-09-01 08:00", "source": "企微"}, {"at": "2026-09-01 17:30", "source": "企微"}]
    assert not {"issues", "requests", "adjustedRequests", "unattributedPunches", "review", "decidedBy", "overnightMatch"} & set(row)
    assert (row["lateMinutes"], row["scheduledShiftDiff"]) == (0, 0)


async def test_evidence_date_range_limits_day_rows_not_summaries(mock_api):
    _mock(mock_api, _september(_ABNORMAL))
    out = await _run(date_from="2026-09-05", date_to="2026-09-20")
    whole = await _run()
    assert [d["date"] for d in out.structured["days"]] == ["2026-09-08", "2026-09-15"]
    assert out.structured["daysOmitted"]["count"] == 14
    assert out.structured["profile"] == whole.structured["profile"] and out.structured["firstIssueDate"] == "2026-09-01"
    named = await _run(sections=["days"], date_from="2026-09-29")
    assert [d["date"] for d in named.structured["days"]] == ["2026-09-29", "2026-09-30"]
    assert_matches_output_schema(employee_evidence.SPEC, out)


async def test_evidence_bad_section_or_date_range_refused(mock_api):
    _mock(mock_api, _september())
    assert (await _run(sections=["profile"])).is_error
    for args in ({"date_from": "2026-08-31"}, {"date_to": "2026-10-01"}, {"date_from": "2026-09-20", "date_to": "2026-09-10"}, {"date_from": "2026/09/01"}):
        out = await _run(**args)
        assert out.is_error and "days" not in out.structured, args


async def test_evidence_overview_picks_absence_and_rest_day_punches_before_date(mock_api):
    # 天天迟到，09-27 整天旷工，09-20 休息日有卡：概览先挑旷工与休息日有卡的天，再按日期补满
    days = [pday(f"2026-09-{n:02d}", punches=("08:20", "17:30"), flags=1) for n in range(1, 31)]
    days[26] = pday("2026-09-27", punches=(), flags=16, absent=480)
    days[19] = pday("2026-09-20", kind=1, punches=("09:00", "12:00"))
    _mock(mock_api, days)
    out = await _run()
    dates = [d["date"] for d in out.structured["days"]]
    assert dates == [f"2026-09-{n:02d}" for n in range(1, 9)] + ["2026-09-20", "2026-09-27"]
    assert out.structured["truncated"] == {"days": 20}
    # 截断提示指向没给的第一天
    assert "date_from=2026-09-09" in _next_step(out)
    assert_matches_output_schema(employee_evidence.SPEC, out)


async def test_evidence_narrowed_calls_do_not_repeat_known_differences(mock_api):
    employee_evidence.KNOWLEDGE = _budget_knowledge()
    try:
        _mock(mock_api, _september(_ABNORMAL))
        overview = await _run()
        named = await _run(sections=["days"])
        ranged = await _run(date_from="2026-09-10")
    finally:
        employee_evidence.KNOWLEDGE = None
    assert len(overview.structured["related"]) > 0
    for out in (named, ranged):
        assert out.structured["related"] is None and "related" not in out.structured["unavailable"]
        assert "企微：" not in out.text
        assert_matches_output_schema(employee_evidence.SPEC, out)
