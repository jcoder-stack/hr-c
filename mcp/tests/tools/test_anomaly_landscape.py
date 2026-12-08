import json
from datetime import date, datetime, timedelta, timezone

import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.evidence import _NO_VERDICT_WORDS
from hrc_mcp.knowledge import KnowledgeBase
from hrc_mcp.tools import anomaly_landscape
from ..schema_check import assert_matches_output_schema
from .fixtures import BASE

PERIOD = {"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0}
PREV = {"code": "2026-08", "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "status": 1}
REQUEST_KINDS = ("leave", "outing", "business-trip", "makeup")


def fact(eid: str, day: str, *, kind: int = 0, punches: int = 2, absent: int = 0, scheduled: int = 480, flags: int = 0,
         group: str = "g1", shift: str = "s1", first: str | None = None, planned: str | None = None, late: int = 0,
         account: str | None = "", mode: int = 0, expected: str | None = "") -> dict:
    """expected 不给时与 planned 相同（固定班）；弹性班的当天应到按到岗推算。"""
    return {"employeeId": eid, "weComAccount": f"acc_{eid}" if account == "" else account, "departmentName": "公司/生产部",
            "date": f"{day}T00:00:00", "kind": kind, "settlementMode": mode, "attendanceGroupId": group, "shiftId": shift,
            "scheduledMinutes": scheduled if kind == 0 else 0, "punchCount": punches,
            "plannedStartUtc": planned, "plannedEndUtc": None, "expectedStartUtc": planned if expected == "" else expected, "expectedEndUtc": None,
            "firstCheckInUtc": first, "lastCheckOutUtc": None,
            "issueFlags": flags, "lateMinutes": late, "earlyLeaveMinutes": 0, "absentMinutes": absent,
            "leaveMinutes": 0, "outingMinutes": 0, "businessTripMinutes": 0, "corrected": False}


def _paged(rows: list[dict]):
    def handler(request):
        skip = int(request.url.params.get("SkipCount", "0"))
        return httpx.Response(200, json={"items": rows if skip == 0 else [], "totalCount": len({r["employeeId"] for r in rows})})
    return handler


def _mock(mock_api, facts: list[dict], *, prev_facts: list[dict] | None = None, calendars: list[dict] | None = None,
          pending: dict[str, list[dict]] | None = None, approved: dict[str, list[dict]] | None = None, request_status: int = 200,
          unbound: list[dict] | None = None, employees: list[dict] | None = None, batches: list[dict] | None = None,
          groups_status: int = 200, prev_status: int = 200, employees_status: int = 200, batches_status: int = 200,
          people: list[dict] | None = None, groups: list[dict] | None = None):
    routes = {}
    mock_api.get(f"/api/attendance/periods/{PERIOD['code']}").mock(return_value=httpx.Response(200, json=PERIOD))
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [PREV, PERIOD]}))
    routes["facts"] = mock_api.get(f"/api/attendance/periods/{PERIOD['code']}/day-facts").mock(side_effect=_paged(facts))
    routes["prev"] = mock_api.get(f"/api/attendance/periods/{PREV['code']}/day-facts").mock(
        side_effect=_paged(prev_facts or []) if prev_status == 200 else lambda request: httpx.Response(prev_status, json={}))
    mock_api.get("/api/attendance/holiday-calendars").mock(return_value=httpx.Response(200, json={"items": calendars or []}))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"items": [{"id": "s1", "name": "白班", "type": 0}, {"id": "s2", "name": "夜班", "type": 0}, {"id": "s3", "name": "自由打卡", "type": 2}, {"id": "s4", "name": "弹性", "type": 1}]}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(
        groups_status, json={"items": groups or [{"id": "g1", "name": "组一"}, {"id": "g2", "name": "组二"}]} if groups_status == 200 else {}))
    for kind in REQUEST_KINDS:
        def handler(request, kind=kind):
            if request_status != 200:
                return httpx.Response(request_status, json={"error": {"code": "Attendance:010399", "message": "单据服务暂时不可用"}})
            source = pending if request.url.params.get("Status") == "2" else approved
            rows = (source or {}).get(kind, [])
            return httpx.Response(200, json={"items": rows, "totalCount": len(rows)})
        routes[kind] = mock_api.get(f"/api/attendance/{kind}-requests").mock(side_effect=handler)
    routes["people"] = mock_api.get("/api/attendance/issues/by-employee").mock(
        return_value=httpx.Response(200, json={"items": people or [], "totalCount": len(people or [])}))
    mock_api.get("/api/attendance/imports").mock(return_value=httpx.Response(
        batches_status, json={"items": batches or []} if batches_status == 200 else {}))
    routes["unbound"] = mock_api.get("/api/attendance/wecom-accounts").mock(
        return_value=httpx.Response(200, json={"items": unbound or [], "totalCount": len(unbound or [])}))
    routes["employees"] = mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(
        employees_status, json={"items": employees or [], "totalCount": len(employees or [])} if employees_status == 200 else {}))
    return routes


async def _run(**arguments):
    return await anomaly_landscape.run(HrcApi(BASE), "tok", {"period": "2026-09", **arguments}, today=date(2026, 10, 5))


def _day_rows(day: str, absent_people: int, total: int = 10) -> list[dict]:
    return [fact(f"e{i}", day, absent=480 if i < absent_people else 0, punches=0 if i < absent_people else 2, flags=16 if i < absent_people else 0)
            for i in range(total)]


async def test_days_ranked_by_ratio(mock_api):
    facts = _day_rows("2026-09-25", 0) + _day_rows("2026-09-26", 1) + _day_rows("2026-09-27", 5)
    # 全员休息的一天：应出勤 0 人，不能进中位数，也不该有倍数
    facts += [fact(f"e{i}", "2026-09-28", kind=1, punches=0) for i in range(10)]
    calendars = [{"id": "c1", "code": "CN", "year": 2026, "name": "国家日历", "isActive": False,
                  "entries": [{"date": "2026-09-27", "type": 2, "description": "国庆补班", "source": 1}]}]
    _mock(mock_api, facts, calendars=calendars)
    out = await _run(sections=["days"])
    days = out.structured["days"]
    assert days[0]["date"] == "2026-09-27"
    assert (days[0]["scheduled"], days[0]["fullDayAbsent"]) == (10, 5)
    # 中位数取 0、0.1、0.5 三天，不含休息日 → 0.1；9/27 是 5 倍
    assert days[0]["ratioToMedian"] == 5
    rest = next(d for d in days if d["date"] == "2026-09-28")
    assert rest["scheduled"] == 0 and rest["ratioToMedian"] is None and rest["dayKinds"] == {"休息日": 10}
    # 已停用的日历照样列出并标明
    assert days[0]["calendar"] == [{"calendar": "国家日历", "isActive": False, "type": "调休上班", "description": "国庆补班", "source": "法定"}]
    assert "（已停用）" in out.text


async def test_groups_offset_quartiles_and_flex_expected_start(mock_api):
    def late_row(eid, minutes, group):
        return fact(eid, "2026-09-02", group=group, planned="2026-09-02T00:00:00Z", first=f"2026-09-02T00:{minutes:02d}:00Z", late=minutes, flags=1)
    facts = [late_row("a", 25, "g1"), late_row("b", 28, "g1"), late_row("c", 30, "g1"), late_row("d", 5, "g2"),
             fact("e", "2026-09-02", group="g2", punches=0, absent=480, flags=16)]
    _mock(mock_api, facts)
    groups = (await _run(sections=["groups"])).structured["groups"]
    assert [(g["group"], g["shift"]) for g in groups] == [("组一", "白班"), ("组二", "白班")]
    assert groups[0]["offset"]["median"] == 28 and groups[0]["offset"]["n"] == 3
    assert groups[0]["people"] == 3 and groups[0]["lateRate"] == 1
    assert groups[1]["zeroPunchPeople"] == 1 and groups[1]["offset"]["n"] == 1

    # 弹性 08:00–09:00 到：08:55 到岗当天应到就是 08:55，不是迟到 55 分
    facts = [fact(e, "2026-09-02", group="g2", shift="s4", planned="2026-09-02T00:00:00Z", expected="2026-09-02T00:55:00Z", first="2026-09-02T00:55:00Z")
             for e in ("a", "b")]
    _mock(mock_api, facts)
    flex = (await _run(sections=["groups"])).structured["groups"][0]
    assert flex["shift"] == "弹性" and flex["offset"]["median"] == 0 and flex["offsetNote"]


def _silent_facts() -> list[dict]:
    # 甲整周期工作日无卡；乙打到 9/10 为止；丙一直在打卡
    days = ["2026-09-01", "2026-09-10", "2026-09-29"]
    rows = [fact("jia", d, punches=0, absent=480, flags=16) for d in days]
    rows += [fact("yi", d, punches=2 if d <= "2026-09-10" else 0, absent=0 if d <= "2026-09-10" else 480, flags=0 if d <= "2026-09-10" else 16) for d in days]
    rows += [fact("bing", d) for d in days]
    return rows


async def test_silent_since_days_narrows_the_list_and_carries_employment(mock_api):
    employees = [{"id": "jia", "name": "姓名甲", "employments": [{"hireDate": "2024-03-01", "leaveDate": "2026-08-15"},
                                                               {"hireDate": "2026-09-01", "leaveDate": "2026-09-09"}]},
                 {"id": "yi", "name": "姓名乙", "employments": [{"hireDate": "2025-01-01", "leaveDate": None}]}]
    _mock(mock_api, _silent_facts(), employees=employees)
    out = await _run(sections=["silent"], silent_since_days=10)
    rows = {r["account"]: r for r in out.structured["silent"]}
    assert set(rows) == {"acc_jia", "acc_yi"}
    assert rows["acc_yi"]["lastPunchDate"] == "2026-09-10" and rows["acc_yi"]["issueDaysAfter"] == 1
    assert out.structured["silentSummary"]["scope"] == "最后打卡早于 2026-09-19" and out.structured["silentSummary"]["people"] == 2
    # 只给与周期重叠的任职段；已登记离职的人和没登记的人要分得开
    assert rows["acc_jia"]["employment"] == [{"hireDate": "2026-09-01", "leaveDate": "2026-09-09"}]
    assert rows["acc_yi"]["employment"] == [{"hireDate": "2025-01-01", "leaveDate": None}]
    assert rows["acc_jia"]["calculatedDays"] == 3


async def test_silent_looks_back_one_period_and_widens_the_request_range(mock_api):
    batches = [{"id": "b1", "kind": 9, "fileName": "x.xlsx", "creationTime": "2026-09-03T02:00:00Z"},
               {"id": "b2", "kind": 0, "fileName": "y.xlsx", "creationTime": "2026-09-20T02:00:00Z"}]
    # 最后打卡在前一周期 8/20：8/21 起的出差也算「此后」，只取本周期的单会漏掉
    approved = {"leave": [{"employeeId": "jia", "status": 0, "leaveType": 2, "dateFrom": "2026-09-05T00:00:00", "dateTo": "2026-09-12T00:00:00"}],
                "business-trip": [{"employeeId": "jia", "status": 0, "dateFrom": "2026-08-21T00:00:00", "dateTo": "2026-08-31T00:00:00"}]}
    employees = [{"id": "jia", "name": "姓名甲", "externalIds": [{"provider": 0, "value": "acc_jia"}]}]
    unbound = [{"account": "acc_jia_new", "seenNames": ["姓名甲"], "status": 0}]
    routes = _mock(mock_api, _silent_facts(), prev_facts=[fact("jia", "2026-08-20"), fact("jia", "2026-08-25", punches=0)],
                   batches=batches, approved=approved, employees=employees, unbound=unbound)
    out = await _run(sections=["silent"])
    row = next(r for r in out.structured["silent"] if r["account"] == "acc_jia")
    assert row["lastPunchDate"] == "2026-08-20"
    assert routes["prev"].calls.last.request.url.params.get_list("EmployeeIds") == ["jia"]
    assert sorted(row["coveredBy"], key=lambda c: c["from"]) == [{"kind": "出差", "from": "2026-08-21", "to": "2026-08-31"},
                                                                 {"kind": "请假", "from": "2026-09-05", "to": "2026-09-12"}]
    params = routes["business-trip"].calls.last.request.url.params
    assert (params["From"], params["Status"]) == ("2026-08-21", "0")
    assert row["accountBound"] is True and row["sameNameUnbound"] == ["acc_jia_new"]
    assert row["rosterImport"] == {"date": "2026-09-03", "kind": "HR 花名册"}


async def test_pending_intersects_issue_days(mock_api):
    facts = [fact("jia", "2026-09-26"), fact("jia", "2026-09-27", punches=0, absent=480, flags=16),
             fact("yi", "2026-09-27", punches=0, absent=480, flags=16)]
    pending = {"leave": [{"employeeId": "jia", "status": 2, "dateFrom": "2026-09-26T00:00:00", "dateTo": "2026-09-27T00:00:00"}]}
    routes = _mock(mock_api, facts, pending=pending)
    out = await _run(sections=["pending"])
    assert out.structured["pending"] == [{"account": "acc_jia", "name": None, "department": "公司/生产部", "days": 1, "dates": ["2026-09-27"], "kinds": ["请假"]}]
    params = routes["leave"].calls.last.request.url.params
    assert params.get("Status") == "2" and "EmployeeId" not in params

    # 没有企微账号：姓名单列，account 只放企微账号，免得姓名被当成账号
    facts = [fact("jia", "2026-09-27", punches=0, absent=480, flags=16, account=None)]
    pending = {"leave": [{"employeeId": "jia", "employeeName": "姓名甲", "status": 2, "dateFrom": "2026-09-27T00:00:00", "dateTo": "2026-09-27T00:00:00"}]}
    _mock(mock_api, facts, pending=pending)
    out = await _run(sections=["pending"])
    assert (out.structured["pending"][0]["account"], out.structured["pending"][0]["name"]) == (None, "姓名甲")
    assert_matches_output_schema(anomaly_landscape.SPEC, out)


async def test_section_filter_only_calls_needed(mock_api):
    routes = _mock(mock_api, _day_rows("2026-09-27", 5))
    out = await _run(sections=["days"])
    assert out.structured["days"] and not out.is_error
    assert not any(routes[k].called for k in (*REQUEST_KINDS, "unbound"))
    # 整天旷工者要带姓名，员工名单取一次
    assert routes["employees"].call_count == 1

    # 默认概览只为未复核人数取一次总数（Reviewed=false、一行），不取全部异常人
    before = len(routes["people"].calls)
    out = await _run()
    assert out.structured["people"] is None
    assert [r.request.url.params["MaxResultCount"] for r in routes["people"].calls[before:]] == ["1"]
    out = await _run(sections=["people"])
    assert out.structured["people"] == []


async def test_block_failure_others_returned(mock_api):
    _mock(mock_api, _day_rows("2026-09-27", 5), request_status=500)
    out = await _run(sections=["days", "pending"])
    assert not out.is_error and out.structured["days"]
    assert out.structured["unavailable"]["pending"] == "单据服务暂时不可用"
    assert out.structured["pending"] is None
    # 没要的块也是 None，不能写成空列表让人读成「没有」
    assert out.structured["silent"] is None and out.structured["related"] is None
    assert "没取到" in out.text and "Attendance:" not in out.text


async def test_group_names_and_look_back_unavailable_say_not_fetched(mock_api):
    _mock(mock_api, _silent_facts(), groups_status=500, prev_status=403)
    out = await _run(sections=["groups", "silent", "days"])
    row = out.structured["silent"][0]
    assert (row["lastPunchDate"], row["lastPunchFrom"], row["group"]) == (None, "unavailable", None)
    assert out.structured["days"][0]["byGroup"][0]["group"] == "组名没取到"
    assert set(out.structured["unavailable"]) == {"groups.names", "silent.names", "silent.lastPunchDate", "days.names"}
    assert "最后打卡没取到" in out.text and "最后打卡 无" not in out.text and "未知考勤组" not in out.text


async def test_related_gives_hr_fields_and_only_dates_inside_the_period(mock_api, knowledge_dir):
    base = {"metric": "AbsentMinutes", "category": "B", "status": "生效", "authority": "ours", "direction": "系统低", "claim": "企微按整天", "ours": "按分钟", "basis": "b", "example": "e", "caveat": "c"}
    anomaly_landscape.KNOWLEDGE = KnowledgeBase(
        entries=[{**base, "id": "R9"}, {**base, "id": "R10", "dates": "2026-09-20"}, {**base, "id": "R11", "dates": "2026-06-20"}],
        metric_names={}, metrics=set(), shared={}, parse_dates=KnowledgeBase.load(knowledge_dir).parse_dates)
    try:
        _mock(mock_api, _day_rows("2026-09-27", 5))
        out = await _run(sections=["related"])
    finally:
        anomaly_landscape.KNOWLEDGE = None
    assert [e["id"] for e in out.structured["related"]] == ["R9", "R10"]
    assert all(set(e) == {"id", "metric", "category", "status", "authority", "direction", "claim", "ours"} for e in out.structured["related"])
    assert_matches_output_schema(anomaly_landscape.SPEC, out)


async def test_no_verdict_words(mock_api):
    anomaly_landscape.KNOWLEDGE = KnowledgeBase(
        entries=[{"id": "R9", "metric": "AbsentMinutes", "category": "B", "status": "生效", "claim": "企微按整天", "ours": "按分钟", "basis": "b", "caveat": ""}],
        metric_names={}, metrics=set(), shared={})
    try:
        _mock(mock_api, _silent_facts() + _day_rows("2026-09-27", 5))
        out = await _run(silent_since_days=3)
    finally:
        anomaly_landscape.KNOWLEDGE = None
    assert out.structured["related"][0]["id"] == "R9"
    assert "R9" not in out.text
    assert "hrc_get_employee_evidence" in out.text and "推测" in out.text
    for word in _NO_VERDICT_WORDS:
        assert word not in out.text and word not in str(out.structured)


async def test_settlement_mode_labelled_never_filtered(mock_api):
    days = ["2026-09-01", "2026-09-10"]
    facts = [fact("jia", d, punches=0, mode=2) for d in days] + [fact("yi", d, punches=0, absent=480, flags=16) for d in days]
    facts += [fact("bing", d) for d in days]
    _mock(mock_api, facts)
    out = await _run(sections=["groups", "silent"])
    silent = {r["account"]: r["settlementModes"] for r in out.structured["silent"]}
    # 全勤推定的人照样列出，只标核算方式，由模型自己判断不能当无卡证据
    assert silent == {"acc_jia": {"全勤推定": 2}, "acc_yi": {"系统核算": 2}, "acc_bing": {"系统核算": 2}}
    assert out.structured["silentSummary"]["presumedOrManual"] == 1
    assert out.structured["groups"][0]["settlementModes"] == {"全勤推定": 2, "系统核算": 4}


async def test_employee_list_unavailable_is_not_read_as_none(mock_api):
    _mock(mock_api, _no_punch_people(["z"]), employees_status=500, request_status=500)
    out = await _run(sections=["silent", "boundary"])
    row = out.structured["silent"][0]
    assert row["employment"] is None and row["coveredBy"] is None and row["leaveInPeriod"] is None and row["explained"] is None
    assert out.structured["silentSummary"]["noneOfThese"] is None and out.structured["silentSummary"]["noneOfTheseNames"] is None
    assert {"silent.employment", "boundary"} <= set(out.structured["unavailable"]) and out.structured["boundary"] is None
    assert "任职记录没取到" in out.text and "未登记离职日期" not in out.text

    # 名单取到了但里面没有这个人：不知道他的任职段，不能说成「周期内没有登记的任职段」
    _mock(mock_api, _silent_facts(), employees=_employees(["yi", "bing"]))
    out = await _run(sections=["silent"])
    row = next(r for r in out.structured["silent"] if r["account"] == "acc_jia")
    assert row["employment"] is None and row["leaveInPeriod"] is None
    assert "周期内没有登记的任职段" not in out.text


async def test_groups_sorted_by_absolute_offset_with_free_clock_last(mock_api):
    def row(eid, group, shift, first):
        return fact(eid, "2026-09-02", group=group, shift=shift, planned="2026-09-02T00:00:00Z", first=first)
    # 组二 × 白班整组提前 40 分到岗：中位数为负，按绝对值排在最前；自由打卡没有应到时刻，排最后
    facts = [row("a", "g1", "s1", "2026-09-02T00:10:00Z"), row("b", "g2", "s1", "2026-09-01T23:20:00Z"),
             row("c", "g2", "s2", "2026-09-02T00:05:00Z"),
             fact("d", "2026-09-02", shift="s3", planned="2026-09-01T16:00:00Z", first="2026-09-02T00:52:00Z")]
    _mock(mock_api, facts)
    out = await _run(sections=["groups"])
    groups = out.structured["groups"]
    assert [(g["group"], g["shift"]) for g in groups] == [("组二", "白班"), ("组一", "白班"), ("组二", "夜班"), ("组一", "自由打卡")]
    assert groups[-1]["offset"] is None and groups[-1]["offsetNote"] and groups[0]["offsetNote"] is None
    assert_matches_output_schema(anomaly_landscape.SPEC, out)


async def test_days_give_sample_people_and_break_down_by_group(mock_api, monkeypatch):
    monkeypatch.setattr("hrc_mcp.tools.anomaly_landscape._SAMPLE_PEOPLE", 2)
    facts = [fact(f"a{i}", "2026-09-27", group="g1", punches=0, absent=480, flags=16) for i in range(3)]
    facts += [fact("b0", "2026-09-27", group="g2", punches=0, absent=480, flags=16), fact("b1", "2026-09-27", group="g2")]
    _mock(mock_api, facts)
    day = (await _run(sections=["days"])).structured["days"][0]
    assert [p["account"] for p in day["samplePeople"]] == ["acc_a0", "acc_a1"]
    assert [(g["group"], [p["account"] for p in g["samplePeople"]]) for g in day["byGroup"]] == [("组一", ["acc_a0", "acc_a1"]), ("组二", ["acc_b0"])]
    assert [(g["scheduled"], g["fullDayAbsent"], g["punched"]) for g in day["byGroup"]] == [(3, 3, 0), (2, 1, 1)]
    assert all("groupId" not in g for g in day["byGroup"])


async def test_days_count_schedule_sources_and_no_punch_with_requests(mock_api):
    # 周日两组按例外排班上班、其余人按日历休息：要说得出哪些人是例外排班定的，免得当成日历问题
    facts = [{**fact(f"a{i}", "2026-09-27", group="g1"), "decidedBy": 1} for i in range(3)]
    facts += [{**fact(f"b{i}", "2026-09-27", kind=1, punches=0, group="g2"), "decidedBy": 2} for i in range(4)]
    _mock(mock_api, facts)
    out = await _run(sections=["days"])
    day = out.structured["days"][0]
    assert day["decidedBy"] == {"考勤组排班覆盖": 3, "节假日日历": 4}
    assert next(g for g in day["byGroup"] if g["group"] == "组一")["decidedBy"] == {"考勤组排班覆盖": 3}
    assert_matches_output_schema(anomaly_landscape.SPEC, out)

    # 应出勤、有打卡、整天旷工之间差的人：没打卡但当天有请假 / 外出 / 出差
    facts = [{**fact(f"a{i}", "2026-09-05", punches=0), "leaveMinutes": 480} for i in range(2)]
    facts += [{**fact("a2", "2026-09-05", punches=0), "businessTripMinutes": 480}, {**fact("a3", "2026-09-05"), "outingMinutes": 120},
              fact("a4", "2026-09-05", punches=0, absent=480, flags=16)]
    _mock(mock_api, facts)
    day = (await _run(sections=["days"])).structured["days"][0]
    assert day["noPunchWithRequest"] == 3 and day["byGroup"][0]["noPunchWithRequest"] == 3


async def test_overview_counts_every_anomaly_in_scope(mock_api):
    # 甲：两天旷工；乙：一天迟到兼缺下班卡（一天命中两类）、一天正常；丙：只在休息日有行
    facts = [fact("jia", "2026-09-01", punches=0, absent=480, flags=16), fact("jia", "2026-09-02", punches=0, absent=480, flags=16),
             fact("yi", "2026-09-01", late=5, flags=1 | 8), fact("yi", "2026-09-02"),
             fact("bing", "2026-09-06", kind=1, punches=0)]
    facts[2]["corrected"] = True
    routes = _mock(mock_api, facts)
    out = await _run(sections=["days"])
    ov = out.structured["overview"]
    assert (ov["people"], ov["issueDays"], ov["correctedDays"]) == (2, 3, 1)
    assert ov["byType"]["旷工"] == {"days": 2, "people": 1}
    assert ov["byType"]["迟到"] == {"days": 1, "people": 1}
    assert ov["byType"]["缺下班卡"] == {"days": 1, "people": 1}
    assert ov["byType"]["早退"] == {"days": 0, "people": 0}

    # 核算行没取到：概览是 None，不能写成 0
    routes["facts"].mock(side_effect=None, return_value=httpx.Response(500, json={"error": {"message": "后端暂时不可用"}}))
    out = await _run(sections=["days", "people"])
    assert not out.is_error and out.structured["unavailable"]["days"]
    assert "overview" in out.structured and out.structured["overview"] is None


def _company_scale_facts() -> list[dict]:
    # 30 天 × 8 个组 × 每组 40 人，另有 60 人整月无卡：贴近一个 300 多人公司的一个月
    rows = []
    for d in range(1, 31):
        day = f"2026-09-{d:02d}"
        for g in range(8):
            for i in range(40):
                absent = (i + d) % 9 == 0
                rows.append(fact(f"g{g}e{i}", day, group=f"g{g}", account=f"acc_g{g}e{i}_long_account",
                                 punches=0 if absent else 2, absent=480 if absent else 0, flags=16 if absent else 0))
        rows += [fact(f"s{i}", day, punches=0, absent=480, flags=16, account=f"silent_{i}_long_account") for i in range(60)]
    return rows


def _big_knowledge() -> KnowledgeBase:
    entry = {"metric": "AbsentMinutes", "category": "A", "status": "生效", "authority": "wecom",
             "claim": "企微" + "按某种口径计算旷工，" * 8, "ours": "我们" + "按另一种口径计算，" * 8, "basis": "依据" * 20, "caveat": "注意" * 20}
    return KnowledgeBase(entries=[{**entry, "id": f"R{i}"} for i in range(1, 27)], metric_names={}, metrics=set(), shared={})


async def test_named_sections_return_full_rows(mock_api):
    anomaly_landscape.KNOWLEDGE = _big_knowledge()
    try:
        _mock(mock_api, _company_scale_facts())
        out = await _run(sections=["days", "related"])
    finally:
        anomaly_landscape.KNOWLEDGE = None
    s = out.structured
    assert s["detail"] is True
    # 点名给完整的行（各组都在、带全文），放不下预算的行截掉并写明，提示缩小范围
    assert all(len(r["byGroup"]) == 8 for r in s["days"]) and len(s["days"]) + s["truncated"].get("days", 0) == 30
    assert "ours" in s["related"][0]
    assert len(out.text) + len(json.dumps(s, ensure_ascii=False)) < 25000
    assert s["truncated"]["days"] > 0 and "缩小范围" in out.text
    out = await _run(sections=["silent"])
    assert out.structured["truncated"]["silent"] > 0 and "缩小范围" in out.text


def _employee(eid: str, hire: str | None = None, leave: str | None = None) -> dict:
    return {"id": eid, "name": f"姓名{eid}", "employments": [{"hireDate": hire, "leaveDate": leave}]}


async def test_in_latest_roster_known_unknown_and_never_imported(mock_api):
    # 甲没有企微账号、一直在职；乙 9/12 离职，不在 9/20 的花名册里；丙不在员工名单里，不知道
    facts = [{**r, "weComAccount": None} if r["employeeId"] == "jia" else r for r in _silent_facts()]
    employees = [_employee("jia", "2025-01-01"), _employee("yi", "2025-01-01", "2026-09-12")]
    roster_0920 = [{"id": "b1", "kind": 9, "fileName": "x.xlsx", "creationTime": "2026-09-20T02:00:00Z"}]
    _mock(mock_api, facts, employees=employees, batches=roster_0920)
    out = await _run(sections=["silent"])
    rows = {r["account"] or r["name"]: r for r in out.structured["silent"]}
    assert (rows["姓名jia"]["account"], rows["姓名jia"]["accountBound"]) == (None, False)
    assert (rows["姓名jia"]["inLatestRoster"], rows["acc_yi"]["inLatestRoster"], rows["acc_bing"]["inLatestRoster"]) == (True, False, None)
    assert_matches_output_schema(anomaly_landscape.SPEC, out)

    # 花名册在周期之后导入：看的是导入那天在不在职，不是与周期重叠的任职段
    jia_only = [r for r in _silent_facts() if r["employeeId"] == "jia"]
    rehired = [{"id": "jia", "name": "姓名甲", "employments": [{"hireDate": "2024-01-01", "leaveDate": "2026-09-09"},
                                                             {"hireDate": "2026-10-01", "leaveDate": None}]}]
    _mock(mock_api, jia_only, employees=rehired, batches=[{"id": "b1", "kind": 9, "fileName": "x.xlsx", "creationTime": "2026-10-03T02:00:00Z"}])
    row = (await _run(sections=["silent"])).structured["silent"][0]
    assert row["employment"] == [{"hireDate": "2024-01-01", "leaveDate": "2026-09-09"}] and row["inLatestRoster"] is True

    # 导入记录没取到、从没导入过花名册：都是不知道，文字要分开说
    _mock(mock_api, jia_only, employees=[_employee("jia", "2025-01-01")], batches_status=500)
    out = await _run(sections=["silent"])
    assert out.structured["silent"][0]["inLatestRoster"] is None and "花名册情况没取到" in out.text
    _mock(mock_api, jia_only, employees=[_employee("jia", "2025-01-01")], batches=[])
    out = await _run(sections=["silent"])
    assert out.structured["silent"][0]["inLatestRoster"] is None and "没有导入过花名册" in out.text


async def test_boundary_compares_registered_dates_with_first_and_last_punch(mock_api):
    # 甲登记 9/11 离职，最后一次卡在 9/02，9/03–9/11 旷工；乙登记 9/05 入职，9/05 就有卡；丙 9/07 入职，9/09 才有卡，中间请了假
    facts = [fact("a", "2026-09-01"), fact("a", "2026-09-02")]
    facts += [fact("a", f"2026-09-{d:02d}", punches=0, absent=480, flags=16) for d in range(3, 12)]
    facts += [fact("b", f"2026-09-{d:02d}") for d in range(5, 12)]
    facts += [{**fact("c", "2026-09-07", punches=0), "leaveMinutes": 480}, fact("c", "2026-09-08", punches=0, absent=480, flags=16), fact("c", "2026-09-09")]
    facts += [fact("d", "2026-09-11")]
    employees = [_employee("a", "2020-01-01", "2026-09-11"), _employee("b", "2026-09-05"), _employee("c", "2026-09-07"), _employee("d")]
    _mock(mock_api, facts, employees=employees)
    out = await _run(sections=["boundary"])
    rows = out.structured["boundary"]
    assert [(r["account"], r["side"]) for r in rows] == [("acc_a", "leave"), ("acc_c", "hire"), ("acc_b", "hire")]
    a, c, b = rows
    assert {k: a[k] for k in ("registeredDate", "punchDate", "gapFrom", "gapTo", "gapDays", "issueDaysInGap", "coveredDaysInGap")} == {
        "registeredDate": "2026-09-11", "punchDate": "2026-09-02", "gapFrom": "2026-09-03", "gapTo": "2026-09-11", "gapDays": 9, "issueDaysInGap": 9, "coveredDaysInGap": 0}
    assert (c["gapDays"], c["issueDaysInGap"], c["coveredDaysInGap"]) == (2, 1, 1)
    assert (b["gapDays"], b["gapFrom"], b["punchDatesOutside"]) == (0, None, None)
    assert a["group"] == "组一"
    assert_matches_output_schema(anomaly_landscape.SPEC, out)


async def test_boundary_stops_at_the_last_calculated_day_and_counts_settlement_modes(mock_api):
    # 进行中的周期只核算到 9/10，登记 9/20 离职的人还没到日子，不出这一侧
    _mock(mock_api, [fact("a", f"2026-09-{d:02d}") for d in range(1, 11)], employees=[_employee("a", None, "2026-09-20")])
    assert (await _run(sections=["boundary"])).structured["boundary"] == []

    # 全勤推定组新入职的人一直没打卡：空档里的天按全勤推定核算，要标出来
    _mock(mock_api, [fact("a", f"2026-09-0{d}", punches=0, mode=2) for d in (3, 4)], employees=[_employee("a", "2026-09-03")])
    row = (await _run(sections=["boundary"])).structured["boundary"][0]
    assert row["gapDays"] == 2 and row["settlementModes"] == {"全勤推定": 2}


async def test_landscape_carries_data_completeness(mock_api):
    _mock(mock_api, _day_rows("2026-09-27", 5))
    mock_api.get(f"/api/attendance/periods/{PERIOD['code']}").mock(return_value=httpx.Response(200, json={
        **PERIOD,
        "importCoverage": [{"kind": "Punch", "coveredFrom": "2026-09-01", "coveredThrough": "2026-09-30", "lastBatchId": "b1", "skippedNotInRoster": 0},
                           {"kind": "Leave", "coveredFrom": "2026-09-01", "coveredThrough": "2026-09-30", "lastBatchId": "b2", "skippedNotInRoster": 4}]}))
    out = await _run(sections=["days"])
    dc = out.structured["dataCompleteness"]
    assert dc["stale"] is False
    hints = {c["kind"]: c["hints"] for c in dc["importCoverage"]}
    assert hints["打卡"] == [] and len(hints["请假"]) == 1 and "4 行" in hints["请假"][0]
    assert_matches_output_schema(anomaly_landscape.SPEC, out)


def _people_by_review(total: int, *, unreviewed_status: int = 200):
    def handler(request):
        if request.url.params.get("Reviewed") == "false":
            if unreviewed_status != 200:
                return httpx.Response(unreviewed_status, json={"error": {"message": "后端暂时不可用"}})
            return httpx.Response(200, json={"items": [], "totalCount": 37})
        return httpx.Response(200, json={"items": [], "totalCount": total})
    return handler


async def test_landscape_overview_unreviewed(mock_api):
    routes = _mock(mock_api, [fact("jia", "2026-09-01", punches=0, absent=480, flags=16)])
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": [{"id": "d1", "name": "生产部", "parentId": None}]}))
    routes["people"].mock(side_effect=_people_by_review(0))
    out = await _run(sections=["days"], department="生产部")
    assert out.structured["overview"]["unreviewedEmployees"] == 37
    assert routes["people"].call_count == 1
    q = routes["people"].calls.last.request.url.params
    assert q["Reviewed"] == "false" and q["MaxResultCount"] == "1" and q["DepartmentId"] == "d1" and q["From"] == "2026-09-01"
    assert_matches_output_schema(anomaly_landscape.SPEC, out)

    # 未复核人数没取到：是 None 并照实说，其余概览照给
    routes["people"].mock(side_effect=_people_by_review(0, unreviewed_status=500))
    out = await _run(sections=["days"])
    assert not out.is_error and out.structured["overview"]["unreviewedEmployees"] is None
    assert out.structured["overview"]["people"] == 1 and "未复核人数没取到" in out.text


async def test_landscape_people_block_does_not_repeat_unreviewed_count_when_facts_fail(mock_api):
    routes = _mock(mock_api, [])
    routes["facts"].mock(side_effect=None, return_value=httpx.Response(500, json={"error": {"message": "后端暂时不可用"}}))

    out = await _run(sections=["people"])

    assert [r.request.url.params["MaxResultCount"] for r in routes["people"].calls] == ["200"]


async def test_people_named_as_name_and_account_in_every_block(mock_api):
    # 甲有账号有姓名；乙没有账号；丙不在员工名单里，又没有账号：照实说姓名没取到
    facts = [fact("jia", "2026-09-27", punches=0, absent=480, flags=16), fact("yi", "2026-09-27", punches=0, absent=480, flags=16, account=None),
             fact("bing", "2026-09-27", punches=0, absent=480, flags=16, account=None)]
    employees = [_employee("jia", "2025-01-01") | {"name": "姓名甲"}, _employee("yi", "2025-01-01") | {"name": "姓名乙"}]
    pending = {"leave": [{"employeeId": "jia", "employeeName": "姓名甲", "status": 2, "dateFrom": "2026-09-27T00:00:00", "dateTo": "2026-09-27T00:00:00"}]}
    people = [{"employeeId": "jia", "weComAccount": "acc_jia", "employeeName": "姓名甲", "departmentName": "公司/生产部", "attendanceGroupName": "组一", "issueDays": 1},
              {"employeeId": "yi", "weComAccount": None, "employeeName": "姓名乙", "departmentName": "公司/生产部", "attendanceGroupName": "组一", "issueDays": 1}]
    _mock(mock_api, facts, employees=employees, pending=pending, people=people)
    out = await _run(sections=["days", "silent", "pending", "people"])
    s = out.structured
    assert "姓名没取到" in out.text and "None" not in out.text
    assert next(r for r in s["silent"] if r["account"] == "acc_jia")["name"] == "姓名甲"
    assert (s["pending"][0]["account"], s["pending"][0]["name"]) == ("acc_jia", "姓名甲")
    # 姓名不进 account：没有企微账号就是 None
    assert {r["name"]: r["account"] for r in s["people"]} == {"姓名甲": "acc_jia", "姓名乙": None}
    assert "sampleAccounts" not in s["days"][0]
    assert s["days"][0]["samplePeople"] == [{"name": "姓名甲", "account": "acc_jia"}, {"name": "姓名乙", "account": None}, {"name": None, "account": None}]
    assert_matches_output_schema(anomaly_landscape.SPEC, out)


def _no_punch_people(ids: list[str], **mode_by_id) -> list[dict]:
    return [fact(i, d, punches=0, absent=480, flags=16, mode=mode_by_id.get(i, 0)) for i in ids for d in ("2026-09-01", "2026-09-10")]


def _employees(ids: list[str]) -> list[dict]:
    return [_employee(i, "2025-01-01") for i in ids]


async def test_silent_unexplained_first_and_names_up_to_ten(mock_api):
    approved = {"leave": [{"employeeId": "a", "status": 0, "leaveType": 2, "dateFrom": "2026-09-01T00:00:00", "dateTo": "2026-09-30T00:00:00"}]}
    leaver = _employee("y", "2025-01-01", "2026-09-12")
    _mock(mock_api, _no_punch_people(["a", "b", "y", "z"], b=2), employees=_employees(["a", "b", "z"]) + [leaver], approved=approved)
    out = await _run(sections=["silent"])
    rows = out.structured["silent"]
    # 同样没有打过卡：请满月假的 a、全勤推定的 b 有解释，什么都没有的 z 排前；离职日在本周期的 y 也算有解释，仍排最后
    assert [r["account"] for r in rows] == ["acc_z", "acc_a", "acc_b", "acc_y"]
    assert [r["explained"] for r in rows] == [False, True, True, True]
    summary = out.structured["silentSummary"]
    assert (summary["people"], summary["coveredByRequests"], summary["presumedOrManual"], summary["leaveInPeriod"]) == (4, 1, 1, 1)
    assert summary["noneOfThese"] == 1 and summary["noneOfTheseNames"] == ["姓名z（acc_z）"] and summary["noneOfTheseMore"] == 0
    assert_matches_output_schema(anomaly_landscape.SPEC, out)

    # 最多点名 10 人，其余说另有几人
    ids = [f"p{i:02d}" for i in range(12)]
    _mock(mock_api, _no_punch_people(ids), employees=_employees(ids))
    summary = (await _run(sections=["silent"])).structured["silentSummary"]
    assert summary["noneOfThese"] == 12 and len(summary["noneOfTheseNames"]) == 10 and summary["noneOfTheseMore"] == 2


async def test_silent_unexplained_first_only_among_whole_period_no_punch(mock_api):
    # z 整周期无卡、什么解释都没有；y 打到 9/09，之后请了一天假；x 一直打到 9/30，没有要解释的
    days = ["2026-09-01", "2026-09-09", "2026-09-10", "2026-09-30"]
    facts = [fact("z", d, punches=0, absent=480, flags=16) for d in days]
    facts += [fact("y", d, punches=2 if d <= "2026-09-09" else 0, absent=0 if d <= "2026-09-09" else 480, flags=0 if d <= "2026-09-09" else 16) for d in days]
    facts += [fact("x", d) for d in days]
    approved = {"leave": [{"employeeId": "y", "status": 0, "leaveType": 2, "dateFrom": "2026-09-10T00:00:00", "dateTo": "2026-09-10T00:00:00"}]}
    _mock(mock_api, facts, employees=_employees(["x", "y", "z"]), approved=approved)
    out = await _run(sections=["silent"])
    rows = out.structured["silent"]
    # 「没有解释的排前」只在整周期无卡的人里起作用；还在打卡的人照最后打卡日排，不因为「没有要解释的」被提前
    assert [r["account"] for r in rows] == ["acc_z", "acc_y", "acc_x"]
    assert [(r["noWorkdayPunch"], r["explained"]) for r in rows] == [(True, False), (False, True), (False, False)]


async def test_known_is_not_a_section(mock_api):
    _mock(mock_api, _day_rows("2026-09-27", 5))
    out = await _run(sections=["days", "known"])
    assert out.is_error and "known" in out.text
    assert "known" not in anomaly_landscape.INPUT_SCHEMA["properties"]["sections"]["items"]["enum"]


def _live_scale() -> dict:
    """贴近线上 9 月：380 人 30 天 8 个组，组名与部门路径偏长，排班来源、节假日日历、入离职、审批中单据都有；返回 _mock 的参数。"""
    groups = [{"id": f"g{g}", "name": f"生产中心第{g + 1}车间两班倒考勤组"} for g in range(8)]
    calendars = [{"id": "c1", "name": "2026 年国家法定节假日", "isActive": True, "entries": [
        {"date": "2026-09-27", "type": 2, "description": "国庆节调休上班", "source": 1}, {"date": "2026-09-25", "type": 1, "description": "公司周年庆放假一天", "source": 0}]}]
    facts, employees, pending = [], [], []
    for d in range(1, 31):
        day = f"2026-09-{d:02d}"
        for g in range(8):
            for i in range(40):
                eid = f"g{g}e{i}"
                absent = (i + d) % 9 == 0 or (d == 27 and i % 3 == 0)
                night = i % 2
                start = datetime(2026, 9, d, 12 if night else 0, tzinfo=timezone.utc)
                first = (start + timedelta(minutes=(i * 7) % 60 - 30 + g * 4 - night * 9)).isoformat().replace("+00:00", "Z")
                row = fact(eid, day, group=f"g{g}", shift="s2" if night else "s1", account=f"wecom_{eid}_account",
                           planned=start.isoformat().replace("+00:00", "Z"), first=None if absent else first,
                           punches=0 if absent else 2, absent=480 if absent else 0, flags=16 if absent else (1 if i % 11 == 0 else 0), late=7 if i % 11 == 0 else 0)
                facts.append({**row, "departmentName": f"公司/生产中心/第{g + 1}车间/装配{i % 4 + 1}线", "decidedBy": 1 if i % 13 == 0 else 3})
        for i in range(60):
            facts.append({**fact(f"s{i}", day, punches=0, absent=480, flags=16, account=f"silent_{i}_wecom_account", group=f"g{i % 8}"),
                          "departmentName": "公司/生产中心/待分配人员", "decidedBy": 3})
    for g in range(8):
        for i in range(40):
            leave = "2026-09-18" if i % 17 == 0 else None
            hire = "2026-09-08" if i % 19 == 0 else "2023-03-01"
            employees.append({"id": f"g{g}e{i}", "name": f"员工{g}{i:02d}", "employments": [{"hireDate": hire, "leaveDate": leave}]})
            if i % 9 == 0:
                pending.append({"employeeId": f"g{g}e{i}", "employeeName": f"员工{g}{i:02d}", "dateFrom": "2026-09-09", "dateTo": "2026-09-09"})
    employees += [{"id": f"s{i}", "name": f"静默{i:02d}", "employments": [{"hireDate": "2024-01-01", "leaveDate": "2026-09-20" if i % 4 == 0 else None}]} for i in range(60)]
    return {"facts": facts, "employees": employees, "calendars": calendars, "groups": groups, "pending": {"leave": pending},
            "batches": [{"kind": 7, "creationTime": "2026-09-30T02:00:00Z"}]}


def _live_knowledge() -> KnowledgeBase:
    # 线上知识库与异常相关的条目约 25 条，企微说法第一句约 60 字、全文约 150 字
    metrics = ("AbsentMinutes", "LateMinutes", "DayStatus", "ScheduledDays")
    entries = [{"id": f"R{i}", "metric": metrics[i % len(metrics)], "category": "B", "status": "生效", "authority": "ours", "direction": "系统高",
                "claim": "企微把连续缺卡超过半天的工作日按整天旷工折算并在月报里单列为旷工天数，不再拆成迟到或早退。" + "例外是排了调休上班的组按调休日处理；" * 3,
                "ours": "我们按应到应走逐段比对，旷工按分钟累计，迟到早退超过阈值才折算旷工，阈值由考勤组配置决定。" * 2}
               for i in range(1, 26)]
    return KnowledgeBase(entries=entries, metric_names={}, metrics=set(), shared={})


async def test_default_overview_fits_the_result_budget_at_live_scale(mock_api):
    data = _live_scale()
    anomaly_landscape.KNOWLEDGE = _live_knowledge()
    try:
        _mock(mock_api, data["facts"], employees=data["employees"], calendars=data["calendars"], groups=data["groups"],
              pending=data["pending"], batches=data["batches"])
        out = await _run()
        named = await _run(sections=["days"])
    finally:
        anomaly_landscape.KNOWLEDGE = None
    size = len(out.text) + len(json.dumps(out.structured, ensure_ascii=False))
    named_size = len(named.text) + len(json.dumps(named.structured, ensure_ascii=False))
    print("landscape budget chars: overview", size, "named days", named_size,
          "| rows", {k: len(out.structured[k] or []) for k in ("days", "groups", "silent", "boundary", "pending", "related")},
          "named days rows", len(named.structured["days"]), "truncated", out.structured["truncated"], named.structured["truncated"])
    assert size < 25000 and named_size < 25000
    s = out.structured
    # 每块给出的行加没列全的行数就是全部行；放不下预算时各块先减到文字列的行数，日期块不减
    totals = {"days": 30, "groups": 16, "related": 25, "pending": 40}
    assert all(len(s[k]) + s["truncated"].get(k, 0) == n for k, n in totals.items())
    assert all(len(s[k]) >= 5 for k in ("days", "groups", "silent", "boundary", "pending", "related"))
    # 概览的结构化日期行就是文字里列的那几行
    day_lines = [line for line in out.text.split("\n") if line.startswith("  - ") and "应出勤" in line]
    assert [line[4:9] for line in day_lines] == [r["date"][5:] for r in s["days"]] and len(s["days"]) == 5
    # 点名日期块放不下全部 30 天时只给前面的，并写明另有几行
    assert len(named.structured["days"]) + named.structured["truncated"].get("days", 0) == 30
    assert_matches_output_schema(anomaly_landscape.SPEC, out)
    assert s["detail"] is False
    assert all(len(r["byGroup"]) <= 5 for r in s["days"])
    assert all("samplePeople" not in g and "sampleAccounts" not in g for r in s["days"] for g in r["byGroup"])
    assert 5 <= len(s["silent"]) <= 15 and len(s["silent"]) + s["truncated"]["silent"] == 380 and "rosterImport" not in s["silent"][0]
    assert set(s["related"][0]) == {"id", "category", "authority", "status", "claim"}
    assert s["overview"]["people"] > 0
    # 概览没列全只需点名取全部，不该让人缩小范围
    assert "sections" in out.text and "缩小范围" not in out.text
