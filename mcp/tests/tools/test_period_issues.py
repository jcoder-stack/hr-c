import json
import re
from datetime import datetime, timezone

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import period_issues

from ..schema_check import assert_matches_output_schema
from .fixtures import BASE, mock_employee, mock_period, mock_period_for_date

# 2026-08 已结束、2026-10 进行中
NOW = datetime(2026, 10, 7, 2, 0, tzinfo=timezone.utc)

SUMMARIES = {"totalCount": 3, "items": [
    {"employeeId": "e1", "employeeName": "张三", "weComAccount": "zhangsan", "departmentName": "生产部/一线", "attendanceGroupName": "大小周考勤",
     "issueDays": 3, "reviewedDays": 1, "unreviewedDays": 2, "absentDays": 2, "lateDays": 0, "earlyLeaveDays": 0, "missingCheckInDays": 1, "missingCheckOutDays": 1},
    {"employeeId": "e2", "employeeName": "李四", "weComAccount": "lisi", "departmentName": "研发中心", "attendanceGroupName": "考勤组0（高管）",
     "issueDays": 1, "reviewedDays": 1, "unreviewedDays": 0, "absentDays": 0, "lateDays": 1, "earlyLeaveDays": 0, "missingCheckInDays": 0, "missingCheckOutDays": 0}]}
ISSUES = {"totalCount": 1, "items": [{"employeeId": "e1", "employeeName": "张三", "weComAccount": "zhangsan", "departmentName": "生产部/一线", "attendanceGroupName": "大小周考勤",
                                      "date": "2026-08-05", "issueFlags": "MissingCheckOut", "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0,
                                      "makeupDeadlineUtc": "9999-12-31T23:59:59.9999999", "status": 0, "reviewed": False}]}


@pytest.fixture(autouse=True)
def _fresh_period(mock_api):
    mock_period(mock_api)
    mock_period_for_date(mock_api)
    # 概况会取全范围的按人汇总、逐日异常与审批中单据；测试没登记时给空，要数据的测试同一路径重新 mock 即覆盖
    for path in ("issues/by-employee", "issues", "leave-requests", "outing-requests", "business-trip-requests", "makeup-requests"):
        mock_api.get(f"/api/attendance/{path}").mock(return_value=httpx.Response(200, json={"totalCount": 0, "items": []}))


def _paged(rows: list[dict]):
    """按 SkipCount / MaxResultCount 切页，按 IssueTypes / Reviewed / Status 筛：模拟后端分页与筛选，totalCount 是筛完的全量。"""
    def handler(request):
        q = request.url.params
        hit = rows
        types = q.get_list("IssueTypes")
        if types:
            hit = [r for r in hit if any(r.get(_FIELD[t]) for t in types)] if "issueDays" in (rows[0] if rows else {}) else [r for r in hit if any(t in str(r.get("issueFlags")) for t in types)]
        if q.get("Reviewed") is not None:
            want = q["Reviewed"] == "true"
            hit = [r for r in hit if ((r.get("unreviewedDays") or 0) == 0) == want] if "issueDays" in (rows[0] if rows else {}) else [r for r in hit if bool(r.get("reviewed")) == want]
        if q.get("Status"):
            hit = [r for r in hit if r.get("status") == q["Status"]]
        skip, take = int(q.get("SkipCount", 0)), int(q.get("MaxResultCount", 1000))
        return httpx.Response(200, json={"totalCount": len(hit), "items": hit[skip:skip + take]})
    return handler


def _tables(text: str) -> list[list[list[str]]]:
    """依据段里的 Markdown 表：每张表是行的列表，每行按未转义的「|」切成单元格（含表头与分隔行）。"""
    basis = text.split("③ 依据 ")[1].split("④")[0]
    tables, cur = [], []
    for ln in basis.splitlines():
        if ln.startswith("|"):
            cur.append([c.strip().replace("\\|", "|") for c in re.split(r"(?<!\\)\|", ln)[1:-1]])
        elif cur:
            tables.append(cur)
            cur = []
    return tables + ([cur] if cur else [])


def _row(table: list[list[str]], account: str) -> dict[str, str]:
    """表里某人那一行，按表头取值。"""
    return dict(zip(table[0], next(r for r in table[2:] if f"（{account}）" in r[0])))


_FIELD = {"Absent": "absentDays", "Late": "lateDays", "EarlyLeave": "earlyLeaveDays", "MissingCheckIn": "missingCheckInDays", "MissingCheckOut": "missingCheckOutDays"}


def _person(i: int, **kw) -> dict:
    row = {"employeeId": f"e{i}", "employeeName": f"员工{i}", "weComAccount": f"u{i}", "departmentName": "生产部", "attendanceGroupName": "大小周考勤",
           "issueDays": 1, "reviewedDays": 0, "confirmedDays": 0, "unreviewedDays": 1,
           "absentDays": 0, "lateDays": 0, "earlyLeaveDays": 0, "missingCheckInDays": 0, "missingCheckOutDays": 0}
    return {**row, **kw}


def _issue_day(i: int, date: str, flags: str = "MissingCheckIn", *, status: str = "Expired", deadline: str = "2026-09-03T15:59:59Z", reviewed: bool = False) -> dict:
    return {"employeeId": f"e{i}", "employeeName": f"员工{i}", "weComAccount": f"u{i}", "departmentName": "生产部", "attendanceGroupName": "大小周考勤",
            "date": date, "issueFlags": flags, "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0,
            "makeupDeadlineUtc": deadline, "status": status, "reviewed": reviewed}


def _mock_scope(mock_api, people: list[dict], days: list[dict]):
    return (mock_api.get("/api/attendance/issues/by-employee").mock(side_effect=_paged(people)),
            mock_api.get("/api/attendance/issues").mock(side_effect=_paged(days)))

GUID = re.compile(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")


def _size(out) -> int:
    return len(out.text) + len(json.dumps(out.structured, ensure_ascii=False))


def _conclusion(out) -> str:
    return out.text.split("② 结论 ")[1].split("③")[0]


async def test_employee_view_counts_people_per_type(mock_api):
    _mock_scope(mock_api, SUMMARIES["items"], [])

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "employees"})

    t = out.text
    assert "2 人有异常" in t and "1 人还有未复核的天" in t and "旷工 1 人 2 天" in t and "迟到 1 人 1 天" in t
    zhangsan = next(r for r in out.structured["items"] if r["account"] == "zhangsan")
    assert zhangsan["byType"] == {"旷工": 2, "缺上班卡": 1, "缺下班卡": 1}
    assert out.structured["totalCount"] == 2 and out.structured["view"] == "employees"
    assert_matches_output_schema(period_issues.SPEC, out)


async def test_filters_are_resolved_by_name_passed_as_ids_and_echoed_as_names(mock_api):
    dept_id, group_id = "3a1f0000-0000-4000-8000-000000000001", "3a1f0000-0000-4000-8000-000000000002"
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": [{"id": dept_id, "name": "生产部", "parentId": None}]}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [
        {"id": group_id, "name": "大小周考勤", "code": "WC-BIGSMALL"}], "totalCount": 1}))
    mock_employee(mock_api)
    people, days = _mock_scope(mock_api, [], [])

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "department": "生产部", "group": "大小周考勤", "types": ["旷工", "缺下班卡"], "reviewed": False})

    for route in (people, days):
        q = route.calls[0].request.url.params
        assert q["DepartmentId"] == dept_id and q["AttendanceGroupId"] == group_id and q.get_list("IssueTypes") == ["Absent", "MissingCheckOut"]
    assert out.structured["totalCount"] == 0
    assert out.structured["filters"] == {"department": "生产部", "group": "大小周考勤", "employee": None, "types": ["旷工", "缺下班卡"],
                                         "reviewed": False, "status": None}

    mock_api.get("/api/attendance/issues").mock(return_value=httpx.Response(200, json=ISSUES))
    one = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "days", "employee": "张三", "status": "可补"})

    assert one.structured["filters"]["employee"] == "张三（zhangsan）" and one.structured["filters"]["status"] == "可补"
    for o in (out, one):
        assert not GUID.search(json.dumps(o.structured["filters"], ensure_ascii=False))


async def test_overview_counts_full_scope_across_pages(mock_api, monkeypatch):
    monkeypatch.setattr(period_issues, "OVERVIEW_PAGE", 200)
    people = [_person(i, lateDays=1, absentDays=1 if i < 100 else 0, issueDays=2 if i < 100 else 1, unreviewedDays=2 if i < 100 else 1) for i in range(250)]
    by_emp, _ = _mock_scope(mock_api, people, [])

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "employees", "limit": 10})

    ov = out.structured["overview"]
    assert ov["people"] == 250 and ov["days"] == 350
    assert ov["byType"]["迟到"] == {"people": 250, "days": 250} and ov["byType"]["旷工"] == {"people": 100, "days": 100}
    assert ov["review"]["unreviewedPeople"] == 250 and ov["review"]["unreviewedDays"] == 350
    assert [c.request.url.params["SkipCount"] for c in by_emp.calls] == ["0", "200"]
    assert all(c.request.url.params.get("Reviewed") is None for c in by_emp.calls)
    assert out.structured["totalCount"] == 250 and out.structured["returned"] == 10
    assert_matches_output_schema(period_issues.SPEC, out)


async def test_overview_makeup_review_top_dates_and_pending_requests(mock_api):
    people = [_person(0, issueDays=10, reviewedDays=4, confirmedDays=1, unreviewedDays=6),
              _person(1, issueDays=2, reviewedDays=2, confirmedDays=2, unreviewedDays=0)] + [_person(i) for i in range(2, 7)]
    days = ([_issue_day(0, "2026-08-27", status="Open", deadline="2026-09-03T15:59:59Z"),
             _issue_day(1, "2026-08-27", status="Open", deadline="2026-09-01T09:30:00Z"),
             _issue_day(2, "2026-08-27", status="Open", deadline="9999-12-31T23:59:59.9999999")]
            + [_issue_day(i, "2026-08-27") for i in range(3, 5)] + [_issue_day(i, "2026-08-27", "Late") for i in range(5, 7)]
            + [_issue_day(i, "2026-08-10", "Late") for i in range(3)] + [_issue_day(0, "2026-08-11", "Absent")])
    _mock_scope(mock_api, people, days)
    mock_api.get("/api/attendance/leave-requests").mock(side_effect=lambda r: httpx.Response(200, json={"totalCount": 1, "items": [
        {"employeeId": "e0", "status": 2, "dateFrom": "2026-08-10T00:00:00", "dateTo": "2026-08-11T00:00:00"}]} if r.url.params.get("Status") == "2" else {"totalCount": 0, "items": []}))

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    ov = out.structured["overview"]
    assert ov["makeup"] == {"open": 2, "openEarliest": "2026-09-01 17:30", "expired": 8, "noDeadline": 1}
    assert ov["review"] == {"unreviewedPeople": 6, "unreviewedDays": 11, "correctedDays": 3, "confirmedDays": 3}
    assert ov["topDates"][:2] == [{"date": "2026-08-27", "people": 7, "mainType": "缺上班卡"}, {"date": "2026-08-10", "people": 3, "mainType": "迟到"}]
    assert ov["pendingRequests"] == {"people": 1, "days": 2}
    assert "9999" not in out.text


async def test_single_type_sorted_by_that_type(mock_api):
    people = [_person(0, lateDays=1, unreviewedDays=5), _person(1, lateDays=4, unreviewedDays=0),
              _person(2, lateDays=4, unreviewedDays=2), _person(3, lateDays=2, unreviewedDays=9)]
    _mock_scope(mock_api, people, [])

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "types": ["迟到"]})

    assert [it["account"] for it in out.structured["items"]] == ["u2", "u1", "u3", "u0"]


async def test_empty_filtered_result_names_the_filter_not_no_issues(mock_api):
    _mock_scope(mock_api, [_person(i, missingCheckInDays=1) for i in range(100)], [_issue_day(n % 100, f"2026-08-{n % 28 + 1:02d}") for n in range(508)])

    by_status = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "days", "status": "可补"})

    assert by_status.structured["totalCount"] == 0 and by_status.structured["overview"]["makeup"]["expired"] == 508
    assert "没有考勤异常" not in _conclusion(by_status) and "508" in _conclusion(by_status)

    people = [_person(i, lateDays=1) for i in range(30)]
    days = [_issue_day(i, "2026-08-05", "Late") for i in range(30)] + [_issue_day(i, "2026-08-06", "Late") for i in range(12)]
    by_emp, by_day = _mock_scope(mock_api, people, days)

    by_type = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "types": ["早退"]})

    assert by_type.structured["totalCount"] == 0 and not by_type.is_error
    conclusion = _conclusion(by_type)
    assert "没有考勤异常" not in conclusion and "30 人" in conclusion and "42 天" in conclusion
    assert any(not c.request.url.params.get_list("IssueTypes") for c in by_emp.calls)
    assert any(not c.request.url.params.get_list("IssueTypes") for c in by_day.calls)


async def test_overview_partial_failure_and_main_source_failure(mock_api):
    mock_api.get("/api/attendance/issues/by-employee").mock(side_effect=_paged(SUMMARIES["items"]))
    mock_api.get("/api/attendance/issues").mock(return_value=httpx.Response(500, json={"error": {"message": "后端暂时不可用"}}))

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "employees"})

    ov = out.structured["overview"]
    assert not out.is_error and ov["makeup"] is None and ov["topDates"] is None
    assert ov["people"] == 2 and ov["review"]["unreviewedPeople"] == 1 and out.structured["returned"] == 2
    assert "补卡状态没取到" in out.text
    assert_matches_output_schema(period_issues.SPEC, out)

    mock_api.get("/api/attendance/issues/by-employee").mock(return_value=httpx.Response(500, json={"error": {"message": "后端暂时不可用"}}))
    mock_api.get("/api/attendance/issues").mock(side_effect=_paged([]))

    main_down = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    assert main_down.is_error and main_down.structured["outcome"] == "error" and "后端暂时不可用" in main_down.text


async def test_bad_inputs_are_errors(mock_api):
    status_without_days = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "status": "可补"})
    mock_period_for_date(mock_api, {"code": "2026-10", "dateFrom": "2026-09-26", "dateTo": "2026-10-25", "status": 0})
    missing = await period_issues.run(HrcApi(BASE), "tok", {"period": "2027-03"})
    malformed = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026/05"})

    assert status_without_days.is_error is True and "view=days" in status_without_days.text
    assert missing.is_error is True and missing.structured["outcome"] == "not_found" and "格式" not in missing.text and "2027-03" in missing.text
    assert malformed.is_error is True and malformed.structured["outcome"] == "bad_period"


async def test_period_bounds_and_stale_note(mock_api):
    mock_period_for_date(mock_api, {"code": "2026-10", "dateFrom": "2026-09-26", "dateTo": "2026-10-25", "status": 0})
    mock_period(mock_api, "2026-10", importedSinceLastRun=True)
    route = mock_api.get("/api/attendance/issues/by-employee").mock(return_value=httpx.Response(200, json=SUMMARIES))

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-10"})

    q = route.calls.last.request.url.params
    assert q["From"] == "2026-09-26" and q["To"] == "2026-10-25"
    assert "上次重算之后又导入过数据" in out.structured["staleNote"]


async def test_issues_by_day_shows_review_kind(mock_api):
    base = ISSUES["items"][0]
    rows = [{**base, "date": "2026-08-05", "reviewed": False, "reviewKind": 0},
            {**base, "date": "2026-08-06", "reviewed": True, "reviewKind": 1},
            {**base, "date": "2026-08-07", "reviewed": True, "reviewKind": "Confirmed"}]
    mock_api.get("/api/attendance/issues").mock(return_value=httpx.Response(200, json={"totalCount": 3, "items": rows}))

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "days"})

    assert [it["review"] for it in out.structured["items"]] == ["未复核", "已纠正", "确认无误"]


async def test_review_filter_lists_matching_people_but_counts_unreviewed_full_scope(mock_api):
    people = [_person(i, unreviewedDays=1 if i < 180 else 0, reviewedDays=0 if i < 180 else 1) for i in range(220)]
    _mock_scope(mock_api, people, [])

    unreviewed = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "reviewed": False})
    reviewed = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "reviewed": True})

    assert "180 人" in _conclusion(unreviewed) and unreviewed.structured["totalCount"] == 180
    assert "180 人还有未复核的天" in reviewed.text and reviewed.structured["totalCount"] == 40
    assert reviewed.structured["overview"]["review"]["unreviewedPeople"] == 180
    assert_matches_output_schema(period_issues.SPEC, unreviewed)


async def test_days_view_lists_the_rows_of_the_overview_pages(mock_api):
    _, by_day = _mock_scope(mock_api, [_person(0)], ISSUES["items"])

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "days"})

    assert by_day.call_count == 1 and out.structured["returned"] == 1


async def test_review_filter_with_no_rows(mock_api):
    _mock_scope(mock_api, [_person(i) for i in range(261)], [])

    none_reviewed = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "reviewed": True})

    # 零行只说明还没有复核过的，不说明没有异常
    assert "261 人" in _conclusion(none_reviewed)
    assert "没有考勤异常" not in none_reviewed.text
    assert none_reviewed.structured["overview"]["review"]["unreviewedPeople"] == 261 and none_reviewed.structured["totalCount"] == 0
    assert_matches_output_schema(period_issues.SPEC, none_reviewed)

    _mock_scope(mock_api, [], [])
    nothing = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "reviewed": True})
    days_unreviewed = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "days", "reviewed": False})

    assert "这个范围里没有考勤异常。" in nothing.text and "已复核" not in _conclusion(nothing)
    assert "这个范围里没有未复核的异常天。" in days_unreviewed.text


async def test_default_layout_by_type_after_period_end(mock_api):
    people = ([_person(i, lateDays=i + 1, issueDays=i + 1, unreviewedDays=1) for i in range(8)]
              + [_person(8, absentDays=2, issueDays=2, unreviewedDays=2), _person(9, absentDays=1, lateDays=1, issueDays=2, unreviewedDays=0)])
    _mock_scope(mock_api, people, [])

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08"}, now=NOW)

    st = out.structured
    assert st["layout"] == "byType" and st["totalCount"] == 10
    groups = {g["type"]: g for g in st["byTypeGroups"]}
    assert [g["type"] for g in st["byTypeGroups"]] == ["旷工", "迟到"]
    late = groups["迟到"]
    assert late["people"] == 9 and late["days"] == 37 and late["more"] == 4
    assert [r["account"] for r in late["rows"]] == ["u7", "u6", "u5", "u4", "u3"]
    assert late["rows"][0] == {"name": "员工7", "account": "u7", "department": "生产部", "group": "大小周考勤", "days": 8, "unreviewedDays": 1}
    absent = groups["旷工"]
    assert absent["people"] == 2 and absent["days"] == 3 and absent["more"] == 0 and [r["account"] for r in absent["rows"]] == ["u8", "u9"]
    assert st["returned"] == 7 and st["truncated"] == {"rows": 4, "budget": False}
    assert_matches_output_schema(period_issues.SPEC, out)


async def test_by_type_with_reviewed_filter_counts_all_days_of_matching_people(mock_api):
    people = [_person(0, lateDays=3, issueDays=3, unreviewedDays=1, reviewedDays=2), _person(1, lateDays=5, issueDays=5, unreviewedDays=0, reviewedDays=5)]
    _mock_scope(mock_api, people, [])

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "reviewed": False}, now=NOW)

    group = out.structured["byTypeGroups"][0]
    assert group["people"] == 1 and group["days"] == 3 and [r["account"] for r in group["rows"]] == ["u0"]


async def test_default_layout_in_progress_follows_open_makeup(mock_api):
    mock_period(mock_api, "2026-10")
    # u1 截止刚过、后端还没重算：状态仍是可补，清单按后端状态算
    days = [_issue_day(0, "2026-10-02", status="Open", deadline="2026-10-09T15:59:59Z"),
            _issue_day(1, "2026-10-03", status="Open", deadline="2026-10-07T01:00:00Z"),
            _issue_day(2, "2026-10-01", "Absent", status="Expired", deadline="2026-10-06T15:59:59Z"),
            _issue_day(3, "2026-10-04", status="Open", deadline="9999-12-31T23:59:59.9999999"),
            _issue_day(4, "2026-10-05", status="Open", deadline="2026-10-12T15:59:59Z")]
    _mock_scope(mock_api, [_person(i) for i in range(5)], days)

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-10"}, now=NOW)

    st = out.structured
    assert st["layout"] == "makeup" and st["totalCount"] == 3 and st["byTypeGroups"] is None
    assert [(it["account"], it["date"]) for it in st["items"]] == [("u1", "2026-10-03"), ("u0", "2026-10-02"), ("u4", "2026-10-05")]
    assert st["items"][0]["makeupDeadline"] == "2026-10-07 09:00" and st["items"][0]["makeup"] == "可补"
    assert all("employeeId" not in it and "attendanceDayId" not in it for it in st["items"])
    assert_matches_output_schema(period_issues.SPEC, out)

    expired = [_issue_day(i, "2026-10-01", "Late", status="Expired", deadline="2026-10-06T15:59:59Z") for i in range(3)]
    _mock_scope(mock_api, [_person(i, lateDays=1) for i in range(3)], expired)

    no_makeup = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-10"}, now=NOW)

    assert no_makeup.structured["layout"] == "byType" and [g["type"] for g in no_makeup.structured["byTypeGroups"]] == ["迟到"]


async def test_explicit_view_keeps_caller_intent(mock_api):
    people = [_person(0, lateDays=1, unreviewedDays=1), _person(1, lateDays=3, unreviewedDays=4)]
    days = [_issue_day(0, "2026-08-05", "Late"), _issue_day(1, "2026-08-03", "Late")]
    _mock_scope(mock_api, people, days)

    by_day = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "days"}, now=NOW)
    by_person = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "employees"}, now=NOW)
    one_type = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "types": ["迟到"]}, now=NOW)

    assert by_day.structured["layout"] == "days" and by_day.structured["byTypeGroups"] is None
    assert [it["date"] for it in by_day.structured["items"]] == ["2026-08-05", "2026-08-03"]
    assert by_person.structured["layout"] == "employees" and [it["account"] for it in by_person.structured["items"]] == ["u1", "u0"]
    assert one_type.structured["layout"] == "employees" and one_type.structured["byTypeGroups"] is None
    assert by_day.structured["truncated"] is None


async def test_issue_list_within_budget(mock_api):
    dept = "生产中心/第一事业部/总装车间/装配二线"
    days = [{**_issue_day(i, f"2026-08-{i % 28 + 1:02d}", "Late,MissingCheckOut"), "attendanceDayId": f"00000000-0000-0000-0000-{i:012d}",
             "departmentName": dept, "lateMinutes": 47, "reviewKind": 0} for i in range(200)]
    _mock_scope(mock_api, [_person(i) for i in range(200)], days)

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "days", "limit": 200}, now=NOW)

    st = out.structured
    assert _size(out) <= 25000
    assert 0 < st["returned"] < 200 and st["totalCount"] == 200
    assert st["truncated"] == {"rows": 200 - st["returned"], "budget": True}
    assert all(not ({"employeeId", "attendanceDayId", "issueFlags", "status", "reviewKind"} & it.keys()) for it in st["items"])
    assert "hrc_export" in out.text.split("④ 下一步")[1]


def _by_types(typed: list[dict], whole: list[dict]):
    """后端点名类型时把按人汇总筛成这几类的天：带 IssueTypes 回 typed，不带回 whole，都按页切。"""
    def handler(request):
        q = request.url.params
        rows = typed if q.get_list("IssueTypes") else whole
        skip, take = int(q.get("SkipCount", 0)), int(q.get("MaxResultCount", 1000))
        return httpx.Response(200, json={"totalCount": len(rows), "items": rows[skip:skip + take]})
    return handler


async def test_named_type_adds_the_whole_month(mock_api, monkeypatch):
    monkeypatch.setattr(period_issues, "OVERVIEW_PAGE", 200)
    typed = [_person(i, issueDays=1, unreviewedDays=1, absentDays=1) for i in range(249)] + [
        _person(249, issueDays=3, unreviewedDays=3, absentDays=3, lateDays=1)]
    whole = [_person(i, issueDays=2, unreviewedDays=2, absentDays=1, missingCheckInDays=1) for i in range(249)] + [
        _person(249, issueDays=11, unreviewedDays=11, absentDays=3, lateDays=6, missingCheckInDays=4)]
    route = mock_api.get("/api/attendance/issues/by-employee").mock(side_effect=_by_types(typed, whole))

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "types": ["旷工"], "limit": 1}, now=NOW)

    first = out.structured["items"][0]
    assert first == {"name": "员工249", "account": "u249", "department": "生产部", "group": "大小周考勤",
                     "issueDays": 3, "unreviewedDays": 3, "monthIssueDays": 11, "monthUnreviewedDays": 11}
    unfiltered = [c.request.url.params["SkipCount"] for c in route.calls if not c.request.url.params.get_list("IssueTypes")]
    assert unfiltered == ["0", "200"]
    assert "250 人还有未复核的天（共 252 天）" in _conclusion(out)
    assert_matches_output_schema(period_issues.SPEC, out)


async def test_named_types_without_whole_month_say_so(mock_api):
    typed = [_person(0, issueDays=4, unreviewedDays=2, absentDays=3, lateDays=2, missingCheckInDays=1)]

    def handler(request):
        if not request.url.params.get_list("IssueTypes"):
            return httpx.Response(500, json={"error": {"message": "后端暂时不可用"}})
        return httpx.Response(200, json={"totalCount": 1, "items": typed})
    mock_api.get("/api/attendance/issues/by-employee").mock(side_effect=handler)

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "types": ["旷工", "迟到"]}, now=NOW)

    row = out.structured["items"][0]
    assert row["monthIssueDays"] is None and row["monthUnreviewedDays"] is None
    assert row["byType"] == {"旷工": 3, "迟到": 2}
    [table] = _tables(out.text)
    assert _row(table, "u0")["本月全部异常"] == "没取到"


async def test_one_person_days_fold_shared_makeup_only_when_it_is_the_same(mock_api):
    mock_employee(mock_api)
    base = {**ISSUES["items"][0], "status": "Expired", "makeupDeadlineUtc": "2026-09-03T15:59:59Z"}
    rows = [{**base, "date": "2026-08-05", "issueFlags": "Late", "lateMinutes": 47},
            {**base, "date": "2026-08-06", "issueFlags": "Absent", "absentMinutes": 480, "reviewed": True, "reviewKind": 1}]
    mock_api.get("/api/attendance/issues").mock(return_value=httpx.Response(200, json={"totalCount": 2, "items": rows}))
    mock_period(mock_api, dateFrom="2026-08-01", dateTo="2026-08-31", importCoverage=[
        {"kind": "Punch", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-31", "lastBatchId": "b1", "skippedNotInRoster": 0},
        {"kind": "Leave", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-31", "lastBatchId": "b2", "skippedNotInRoster": 2}])

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "days", "employee": "张三"}, now=NOW)

    st = out.structured
    assert st["sameMakeup"] == "已过期"
    assert st["items"] == [{"date": "2026-08-05", "types": ["迟到"], "lateMinutes": 47, "review": "未复核"},
                           {"date": "2026-08-06", "types": ["旷工"], "absentMinutes": 480, "review": "已纠正"}]
    assert "数据齐备度" in _conclusion(out)
    assert_matches_output_schema(period_issues.SPEC, out)

    mixed = [{**base, "date": "2026-08-05"}, {**ISSUES["items"][0], "date": "2026-08-06"}]
    mock_api.get("/api/attendance/issues").mock(return_value=httpx.Response(200, json={"totalCount": 2, "items": mixed}))

    differing = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "view": "days", "employee": "张三"}, now=NOW)

    assert differing.structured["sameMakeup"] is None
    assert [it["makeup"] for it in differing.structured["items"]] == ["已过期", "未设时限"]
    assert "9999" not in differing.text


async def test_by_type_table_counts_unreviewed_within_the_type(mock_api):
    people = [_person(0, lateDays=3, missingCheckInDays=2, issueDays=4, unreviewedDays=2)]
    days = [_issue_day(0, "2026-08-03", "Late"), _issue_day(0, "2026-08-04", "Late", reviewed=True),
            _issue_day(0, "2026-08-05", "Late,MissingCheckIn"), _issue_day(0, "2026-08-06", "MissingCheckIn", reviewed=True)]
    _mock_scope(mock_api, people, days)

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08"}, now=NOW)

    late, missing = _tables(out.text)
    assert _row(late, "u0")["其中未复核"] == "2" and _row(missing, "u0")["其中未复核"] == "1"


async def test_by_type_over_budget_drops_whole_rows(mock_api):
    dept = "很长的部门名" * 150
    people = [_person(i, departmentName=dept, **{field: 1}) for field in _FIELD.values() for i in range(6)]
    for n, p in enumerate(people):
        p["employeeId"], p["weComAccount"] = f"e{n}", f"u{n}"
    _mock_scope(mock_api, people, [])

    out = await period_issues.run(HrcApi(BASE), "tok", {"period": "2026-08"}, now=NOW)

    st = out.structured
    assert _size(out) <= 25000 and st["truncated"]["budget"] is True
    tables = _tables(out.text)
    assert [len(t) - 2 for t in tables] == [len(g["rows"]) for g in st["byTypeGroups"] if g["rows"]]
    assert sum(len(t) - 2 for t in tables) == st["returned"] < 25
