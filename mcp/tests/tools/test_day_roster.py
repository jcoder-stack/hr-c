import httpx
import pytest

from hrc_mcp.backend import HrcApi, Unauthorized
from hrc_mcp.tools import day_roster
from ..schema_check import assert_matches_output_schema
from .fixtures import BASE

DAY = "2026-10-03"
GROUPS = [{"id": "g1", "name": "一线组"}, {"id": "g2", "name": "行政组"}]
SHIFTS = [{"id": "s1", "name": "早班"}, {"id": "s2", "name": "晚班"}]
DEPTS = [{"id": "d0", "name": "公司", "parentId": None}, {"id": "d1", "name": "生产部", "parentId": "d0"},
         {"id": "d2", "name": "一线", "parentId": "d1"}, {"id": "d3", "name": "行政", "parentId": "d0"}]


def _emp(eid: str, account: str | None, dept: str, hire: str = "2026-01-01", leave: str | None = None) -> dict:
    return {"id": eid, "name": f"员工{eid}", "externalIds": [{"provider": 0, "value": account}] if account else [],
            "departments": [{"departmentId": dept}], "employments": [{"hireDate": hire, "leaveDate": leave}]}


def _row(eid: str, kind: int = 0, shift: str | None = "s1") -> dict:
    return {"employeeId": eid, "date": f"{DAY}T00:00:00", "kind": kind, "shiftId": shift, "attendanceGroupId": "g1"}


def _p(eid: str, account: str | None) -> dict:
    """结构化名单里的一个人：_emp 造的姓名是「员工{eid}」。"""
    return {"name": f"员工{eid}", "account": account}


def _items(rows: list[dict]) -> httpx.Response:
    return httpx.Response(200, json={"items": rows, "totalCount": len(rows)})


def _req(eid: str, status: int = 0, date_from: str = DAY, date_to: str = DAY) -> dict:
    return {"employeeId": eid, "status": status, "dateFrom": date_from, "dateTo": date_to}


def _mock_common(mock_api, employees: list[dict], *, shifts_fail: bool = False, employees_fail: bool = False,
                 leave=(), trip=(), outing=(), requests_fail: tuple[str, ...] = (), groups_forbidden: bool = False,
                 punched: tuple[str, ...] | None = None, off_schedule: list[dict] | None = None, shift_mismatch: list[dict] | None = None, mismatch_total: int | None = None):
    error = httpx.Response(500, json={"error": {"code": "Attendance:010399", "message": "后端暂时不可用"}})
    routes = {}
    routes["off"] = mock_api.get("/api/attendance/punches/unscheduled").mock(return_value=_items(off_schedule or []))
    routes["mismatch"] = mock_api.get("/api/attendance/issues").mock(
        return_value=httpx.Response(200, json={"items": shift_mismatch or [], "totalCount": mismatch_total if mismatch_total is not None else len(shift_mismatch or [])}))
    for kind, rows in (("leave", leave), ("business-trip", trip), ("outing", outing)):
        routes[kind] = mock_api.get(f"/api/attendance/{kind}-requests").mock(return_value=error if kind in requests_fail else _items(list(rows)))
    mock_api.get("/api/attendance/attendance-groups").mock(
        return_value=httpx.Response(403, json={"error": {"code": "x"}}) if groups_forbidden else _items(GROUPS))
    mock_api.get("/api/attendance/shifts").mock(return_value=error if shifts_fail else _items(SHIFTS))
    mock_api.get("/api/attendance/departments").mock(return_value=_items(DEPTS))
    mock_api.get("/api/attendance/employees").mock(return_value=error if employees_fail else _items(employees))
    # 当天有打卡的人取自已核算的逐日结果；punched 为 None 时这天还没核算
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [
        {"code": "2026-10", "dateFrom": "2026-10-01", "dateTo": "2026-10-31", "status": 0}]}))
    facts = [] if punched is None else [{"employeeId": e["id"], "date": f"{DAY}T00:00:00", "punchCount": 2 if e["id"] in punched else 0} for e in employees]
    # 后端按人翻页、读到空页才停：第二页起给空
    routes["facts"] = mock_api.get("/api/attendance/periods/2026-10/day-facts").mock(
        side_effect=lambda r: _items(facts if r.url.params.get("SkipCount") == "0" else []))
    return routes


async def _run(**arguments):
    return await day_roster.run(HrcApi(BASE), "tok", {"date": DAY, **arguments})


async def test_group_view_groups_by_shift_and_day_kind_and_says_it_only_lists_scheduled_people(mock_api):
    employees = [_emp("e1", "zhangsan", "d2"), _emp("e2", "lisi", "d2"), _emp("e3", "wangwu", "d2"),
                 _emp("e4", "zhaoliu", "d2"), _emp("e5", None, "d2"), _emp("e6", "sunqi", "d2")]
    _mock_common(mock_api, employees)
    route = mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items(
        [_row("e1"), _row("e2"), _row("e3", shift="s2"), _row("e4", kind=1, shift=None), _row("e5", kind=2, shift=None),
         _row("e6", kind=4, shift=None)]))

    out = await day_roster.run(HrcApi(BASE), "tok", {"date": "20261003", "group": "一线组"})

    assert out.is_error is False
    assert route.calls.last.request.url.params["From"] == DAY and route.calls.last.request.url.params["To"] == DAY
    working = {w["shift"]: w["people"] for w in out.structured["working"]}
    assert working == {"早班": [_p("e2", "lisi"), _p("e1", "zhangsan")], "晚班": [_p("e3", "wangwu")]}
    non_working = {n["kind"]: n["people"] for n in out.structured["nonWorking"]}
    # 补班换来的放假日与普通周末同属「休息日」，合成一组
    assert non_working == {"休息日": [_p("e6", "sunqi"), _p("e4", "zhaoliu")], "法定节假日": [_p("e5", None)]}
    assert out.structured["scope"] == {"group": "一线组"} and out.structured["date"] == DAY
    assert out.structured["incomplete"] == []


async def test_department_view_includes_sub_departments_and_only_people_employed_that_day(mock_api):
    employees = [_emp("e1", "zhangsan", "d1"), _emp("e2", "lisi", "d2"),
                 _emp("e3", "left_early", "d2", leave="2026-10-02"), _emp("e4", "joins_later", "d2", hire="2026-10-04"),
                 _emp("e5", "admin", "d3"), _emp("e6", "lastday", "d2", leave=DAY),
                 {**_emp("e7", "nohire", "d2"), "employments": [{"hireDate": None, "leaveDate": None}]},
                 {**_emp("e8", "nohire_left", "d2"), "employments": [{"hireDate": None, "leaveDate": "2026-09-30"}]}]
    _mock_common(mock_api, employees)
    route = mock_api.get("/api/attendance/schedules/roster").mock(return_value=httpx.Response(200, json={
        "employees": [], "overrides": [], "days": [_row("e1"), _row("e6", kind=1, shift=None)]}))

    out = await _run(department="生产部")

    assert out.is_error is False
    asked = route.calls.last.request.url.params
    assert sorted(asked.get_list("EmployeeIds")) == ["e1", "e2", "e6", "e7"]
    assert asked["From"] == DAY and asked["To"] == DAY
    assert {w["shift"]: w["people"] for w in out.structured["working"]} == {"早班": [_p("e1", "zhangsan")]}
    assert out.structured["unscheduled"] == [_p("e2", "lisi"), _p("e7", "nohire")]
    assert out.structured["scope"] == {"department": "生产部"}


async def test_department_view_asks_roster_in_batches(mock_api):
    employees = [_emp(f"e{i}", f"user{i:03d}", "d2") for i in range(day_roster._ROSTER_BATCH + 20)]
    _mock_common(mock_api, employees)
    route = mock_api.get("/api/attendance/schedules/roster").mock(side_effect=lambda request: httpx.Response(200, json={
        "employees": [], "overrides": [], "days": [_row(i) for i in request.url.params.get_list("EmployeeIds")]}))

    out = await _run(department="一线")

    assert route.call_count == 2
    sizes = sorted(len(c.request.url.params.get_list("EmployeeIds")) for c in route.calls)
    assert sizes == [20, day_roster._ROSTER_BATCH]
    assert out.structured["working"][0]["count"] == len(employees)
    assert out.structured["unscheduled"] == []


async def test_group_and_department_together_are_refused(mock_api):
    out = await _run(group="一线组", department="生产部")

    assert out.is_error is True
    assert "group" in out.text and "department" in out.text
    assert not mock_api.calls


async def test_ambiguous_group_lists_candidates_instead_of_guessing(mock_api):
    _mock_common(mock_api, [])

    out = await _run(group="组")

    assert out.is_error is True
    assert "一线组" in out.text and "行政组" in out.text


async def test_missing_shift_names_or_accounts_do_not_fail_the_view(mock_api):
    _mock_common(mock_api, [], shifts_fail=True, employees_fail=True)
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items([_row("e1"), _row("e2")]))

    out = await _run(group="一线组")

    assert out.is_error is False
    assert out.structured["working"] == [{"shift": "班次（名称没取到）", "count": 2, "people": []}]
    assert out.structured["incomplete"]
    assert "e1" not in out.text and "Attendance:" not in out.text


async def test_expired_token_is_raised(mock_api):
    _mock_common(mock_api, [])
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=httpx.Response(401))

    with pytest.raises(Unauthorized):
        await _run(group="一线组")


async def test_people_on_approved_leave_trip_or_outing_are_marked_and_pending_counted_apart(mock_api):
    employees = [_emp(f"e{i}", f"user{i}", "d2") for i in range(1, 7)]
    requests = _mock_common(mock_api, employees,
                 leave=[_req("e1"), _req("e2", status=2), _req("e5", status=3)],
                 trip=[_req("e3", date_from="2026-10-01", date_to="2026-10-05"), _req("e1")],
                 outing=[_req("e4", status=2), _req("e6")])
    route = mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items(
        [_row("e1"), _row("e2"), _row("e3"), _row("e4"), _row("e5"), _row("e6", kind=1, shift=None)]))

    out = await _run(group="一线组")

    assert out.is_error is False
    asked = requests["leave"].calls.last.request.url.params
    assert asked["From"] == DAY and asked["To"] == DAY and "EmployeeId" not in asked
    assert {g["kinds"]: [p["account"] for p in g["people"]] for g in out.structured["onRequest"]} == {"请假、出差": ["user1"], "出差": ["user3"]}
    # e6 当天休息，不算在排班上班的人里；e5 的单被驳回
    assert out.structured["pendingRequestCount"] == 2
    assert out.structured["working"][0]["count"] == 5
    assert route.called


async def test_unfetched_request_lists_say_the_count_is_not_deducted(mock_api):
    _mock_common(mock_api, [_emp("e1", "zhangsan", "d2")], requests_fail=("leave", "business-trip", "outing"))
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items([_row("e1")]))

    out = await _run(group="一线组")

    assert out.is_error is False
    assert "onRequest" not in out.structured
    assert "没有扣除" in out.text and "Attendance:" not in out.text


async def test_no_permission_to_read_groups_says_so(mock_api):
    _mock_common(mock_api, [], groups_forbidden=True)

    out = await _run(group="一线组")

    assert out.is_error is True
    assert "没有查看考勤组的权限" in out.text
    assert "名字没能对上" not in out.text


async def test_large_group_shows_only_the_head_count_in_text_but_keeps_every_account_structured(mock_api):
    big = [_emp(f"b{i}", f"big{i:02d}", "d2") for i in range(day_roster._LIST_CAP + 1)]
    small = [_emp("s1", "small1", "d2")]
    _mock_common(mock_api, big + small)
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items(
        [_row(e["id"]) for e in big] + [_row("s1", shift="s2")]))

    out = await _run(group="一线组")

    working = {w["shift"]: w for w in out.structured["working"]}
    assert len(working["早班"]["people"]) == day_roster._LIST_CAP + 1
    assert "big00" not in out.text and "big30" not in out.text
    assert "small1" in out.text


async def test_people_who_punched_that_day_are_listed_including_those_scheduled_to_rest(mock_api):
    # 要把某天改成休息时，得知道谁当天来打了卡，才能问 HR 要不要给他们登记例外排班
    employees = [_emp("e1", "zhangsan", "d2"), _emp("e2", "lisi", "d2"), _emp("e3", "wangwu", "d2")]
    _mock_common(mock_api, employees, punched=("e1", "e3"))
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items([_row("e1"), _row("e2"), _row("e3", kind=1, shift=None)]))

    out = await _run(group="一线组")

    assert out.structured["punched"] == {"count": 2, "people": [_p("e3", "wangwu"), _p("e1", "zhangsan")], "onNonWorking": 1}
    assert_matches_output_schema(day_roster.SPEC, out)


async def test_punches_before_calculation_are_unknown_not_zero(mock_api):
    _mock_common(mock_api, [_emp("e1", "zhangsan", "d2")])
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items([_row("e1")]))

    out = await _run(group="一线组")

    assert out.structured["punched"] is None and "这天还没核算" in out.text
    # 空值也要过输出结构校验，否则客户端拒收整个结果
    assert_matches_output_schema(day_roster.SPEC, out)

    _mock_common(mock_api, [_emp("e1", "zhangsan", "d2")], punched=())
    out = await _run(group="一线组")
    assert out.structured["punched"]["count"] == 0 and "没取到" not in out.text and "还没核算" not in out.text


async def test_company_summary_covers_every_group_and_people_who_punched_without_being_scheduled(mock_api):
    # HR 要拿这份名单和部门长核对排班是不是没更新：带部门、当天排班与每次打卡时刻
    employees = [_emp("e1", "zhangsan", "d2"), _emp("e2", "lisi", "d2"), _emp("e3", "wangwu", "d3")]
    routes = _mock_common(mock_api, employees, punched=("e1", "e3"), off_schedule=[
        {"date": DAY, "employeeId": "e9", "employeeName": "李四", "weComAccount": "lisi", "departments": "公司/生产部",
         "attendanceGroupName": None, "scheduleKind": None, "punchCount": 2, "punchTimesLocal": ["2026-09-27T07:58:00", "2026-09-27T17:31:00"]},
        {"date": DAY, "employeeId": "e8", "employeeName": "王五", "weComAccount": "wangwu", "departments": "公司/生产部",
         "attendanceGroupName": "大小周考勤", "scheduleKind": 1, "punchCount": 1, "punchTimesLocal": ["2026-09-27T08:02:00"]}])
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items([_row("e1"), _row("e2")]))
    mock_api.get("/api/attendance/schedules/groups/g2").mock(return_value=_items([{**_row("e3", kind=1, shift=None), "attendanceGroupId": "g2"}]))

    out = await _run()

    assert out.structured["scope"] == {"all": True}
    assert out.structured["groups"] == [
        {"group": "一线组", "working": 2, "nonWorking": {}, "punched": {"count": 1, "people": [_p("e1", "zhangsan")], "onNonWorking": 0}},
        {"group": "行政组", "working": 0, "nonWorking": {"休息日": 1}, "punched": {"count": 1, "people": [_p("e3", "wangwu")], "onNonWorking": 1}}]
    assert dict(routes["off"].calls.last.request.url.params.multi_items()) == {"Dates": DAY}
    off = out.structured["offSchedulePunched"]
    assert off["count"] == 2 and off["people"][0]["schedule"] == "没有排班" and off["people"][1]["schedule"] == "休息日"
    assert "07:58" in out.text and "17:31" in out.text
    assert_matches_output_schema(day_roster.SPEC, out)


async def test_reviewed_off_schedule_people_are_labelled_and_counted_apart_from_pending(mock_api):
    employees = [_emp("e1", "zhangsan", "d2")]
    review = {"reason": 0, "note": "赶订单", "reviewerName": "HR甲", "reviewedAt": "2026-10-04T09:00:00"}
    _mock_common(mock_api, employees, off_schedule=[
        {"date": DAY, "employeeId": "e9", "employeeName": "李四", "weComAccount": "lisi", "departments": "公司/生产部",
         "attendanceGroupName": None, "scheduleKind": None, "punchCount": 1, "punchTimesLocal": ["2026-10-03T07:58:00"], "review": None},
        {"date": DAY, "employeeId": "e8", "employeeName": "王五", "weComAccount": "wangwu", "departments": "公司/生产部",
         "attendanceGroupName": None, "scheduleKind": 1, "punchCount": 1, "punchTimesLocal": ["2026-10-03T08:02:00"], "review": review}])
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items([_row("e1")]))
    mock_api.get("/api/attendance/schedules/groups/g2").mock(return_value=_items([]))

    out = await _run()

    off = out.structured["offSchedulePunched"]
    assert (off["count"], off["pendingCount"], off["reviewedCount"]) == (2, 1, 1)
    assert off["people"][0]["review"] is None
    assert off["people"][1]["review"] == {"reason": "加班", "note": "赶订单", "reviewer": "HR甲", "reviewedAt": "2026-10-04T09:00:00"}
    assert "待处理 1 人、已核对 1 人" in out.text and "已核对 · 加班" in out.text
    assert_matches_output_schema(day_roster.SPEC, out)


async def test_off_schedule_punches_after_midnight_say_next_day(mock_api):
    # 休息日晚上来上夜班，零点后的卡也归这天；只写时刻会读成当天凌晨
    _mock_common(mock_api, [_emp("e1", "zhangsan", "d2")], off_schedule=[
        {"date": DAY, "employeeId": "e9", "employeeName": "李四", "weComAccount": "lisi", "departments": "公司/生产部",
         "attendanceGroupName": "一线组", "scheduleKind": 1, "punchCount": 2, "punchTimesLocal": ["2026-10-03T19:47:00", "2026-10-04T02:01:00"]}])
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items([_row("e1")]))
    mock_api.get("/api/attendance/schedules/groups/g2").mock(return_value=_items([]))

    out = await _run()

    assert out.structured["offSchedulePunched"]["people"][0]["punches"] == ["19:47", "次日 02:01"]
    assert_matches_output_schema(day_roster.SPEC, out)


async def test_without_punch_permission_the_rest_of_the_summary_still_comes(mock_api):
    employees = [_emp("e1", "zhangsan", "d2")]
    routes = _mock_common(mock_api, employees, punched=("e1",))
    routes["off"].mock(return_value=httpx.Response(403, json={"error": {"code": "Volo.Authorization:010001", "message": "无权限"}}))
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items([_row("e1")]))
    mock_api.get("/api/attendance/schedules/groups/g2").mock(return_value=_items([]))

    out = await _run()

    assert out.structured["offSchedulePunched"] is None and "没取到" in out.text
    assert out.structured["groups"][0]["working"] == 1


async def test_company_summary_also_lists_people_whose_punches_do_not_match_the_shift(mock_api):
    # 排班异常的另一类：排的是上班、实际打卡对不上排的班，同样要拿去核对排班
    employees = [_emp("e1", "zhangsan", "d2")]
    routes = _mock_common(mock_api, employees, punched=("e1",), mismatch_total=1, shift_mismatch=[
        {"employeeId": "e7", "employeeName": "陈七", "weComAccount": "chenqi", "departmentName": "公司/一车间", "date": f"{DAY}T00:00:00", "issueFlags": 32}])
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items([_row("e1")]))
    mock_api.get("/api/attendance/schedules/groups/g2").mock(return_value=_items([]))

    out = await _run()

    params = routes["mismatch"].calls.last.request.url.params
    assert params.get("From") == DAY and params.get("To") == DAY and params.get_list("IssueTypes") == ["ShiftMismatch"]
    assert out.structured["shiftMismatch"]["count"] == 1 and out.structured["shiftMismatch"]["people"][0]["account"] == "chenqi"
    assert "班次与打卡不符" in out.text
    assert_matches_output_schema(day_roster.SPEC, out)


async def test_shift_mismatch_count_is_the_total_not_the_page(mock_api):
    # 一页最多取 200 条；人数要用后端给的总数，不能把一页的条数当人数
    employees = [_emp("e1", "zhangsan", "d2")]
    _mock_common(mock_api, employees, punched=("e1",), mismatch_total=250, shift_mismatch=[
        {"employeeId": f"x{i}", "employeeName": f"员工{i}", "weComAccount": f"a{i}", "departmentName": "公司"} for i in range(200)])
    mock_api.get("/api/attendance/schedules/groups/g1").mock(return_value=_items([_row("e1")]))
    mock_api.get("/api/attendance/schedules/groups/g2").mock(return_value=_items([]))

    out = await _run()

    assert out.structured["shiftMismatch"]["count"] == 250
