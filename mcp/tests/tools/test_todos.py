from datetime import date, datetime, timezone

import httpx
import pytest

from hrc_mcp.backend import HrcApi, Unauthorized
from hrc_mcp.tools import todos
from .fixtures import BASE

TODAY = date(2026, 10, 5)
NOW = datetime(2026, 10, 5, 2, 0, tzinfo=timezone.utc)

AUG = {"code": "2026-08", "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "status": 1}
SEP = {"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0}
OCT = {"code": "2026-10", "dateFrom": "2026-10-01", "dateTo": "2026-10-31", "status": 0}
NOV = {"code": "2026-11", "dateFrom": "2026-11-01", "dateTo": "2026-11-30", "status": 0}


def _punch(through: str) -> list[dict]:
    return [{"kind": 0, "coveredFrom": through[:8] + "01", "coveredThrough": through, "lastBatchId": "b1"}]


def _issue(account: str, day: str, deadline: str | None, flags: str = "MissingCheckOut") -> dict:
    return {"employeeId": account, "employeeName": "某人", "weComAccount": account, "date": day, "issueFlags": flags,
            "makeupDeadlineUtc": deadline, "status": 0, "reviewed": False}


def _mock_periods(mock_api, *periods: dict) -> None:
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": list(periods)}))


def _mock_workbench(mock_api, period: dict, **extra) -> None:
    mock_api.get(f"/api/attendance/periods/{period['code']}").mock(return_value=httpx.Response(200, json={**period, **extra}))


def _mock_issues(mock_api, by_from: dict[str, dict]):
    """by_from[开始日] = {"open": 可补行, "openTotal": 可补总数（默认行数）, "days": 未复核天数, "people": 未复核人数, "all": 全部异常天数}"""
    def issues(req):
        spec = by_from[req.url.params["From"]]
        if req.url.params.get("Status") == "Open":
            rows = spec.get("open", [])
            return httpx.Response(200, json={"totalCount": spec.get("openTotal", len(rows)), "items": rows})
        if req.url.params.get("Reviewed") == "false":
            return httpx.Response(200, json={"totalCount": spec.get("days", 0), "items": []})
        return httpx.Response(200, json={"totalCount": spec.get("all", 0), "items": []})

    mock_api.get("/api/attendance/issues/by-employee").mock(side_effect=lambda req: httpx.Response(
        200, json={"totalCount": by_from[req.url.params["From"]].get("people", 0), "items": []}))
    return mock_api.get("/api/attendance/issues").mock(side_effect=issues)


def _mock_setup(mock_api, code: str, items: list[dict], status: int = 200):
    body = {"items": items, "probeFailed": False} if status == 200 else {"error": {"code": "Attendance:010399", "message": "后端暂时不可用"}}
    return mock_api.get(f"/api/attendance/periods/{code}/setup-issues").mock(return_value=httpx.Response(status, json=body))


def _setup_row(eid: str, kind, account: str | None = None) -> dict:
    return {"type": kind, "employeeId": eid, "weComAccount": account or eid, "employeeName": "某人"}


def _mock_readiness(mock_api, code: str, unreviewed: int = 0, status: int = 200):
    body = {"canClose": False, "blockers": [], "unreviewedEmployees": unreviewed} if status == 200 else {"error": {"message": "x"}}
    return mock_api.get(f"/api/attendance/periods/{code}/close-readiness").mock(return_value=httpx.Response(status, json=body))


def _mock_unbound(mock_api, total: int, accounts: list[str]):
    return mock_api.get("/api/attendance/wecom-accounts").mock(return_value=httpx.Response(
        200, json={"totalCount": total, "items": [{"account": a, "status": 0} for a in accounts]}))


async def test_counts_every_open_period_by_category_and_skips_closed_ones(mock_api):
    _mock_periods(mock_api, AUG, SEP, OCT)
    _mock_workbench(mock_api, SEP, configChangedSinceLastRun=True, configChangedAtUtc="2026-10-02T03:00:00Z",
                    lastRunId="r1", summarizedAtUtc="2026-10-01T01:00:00Z", importCoverage=_punch("2026-09-30"))
    _mock_workbench(mock_api, OCT, importCoverage=_punch("2026-10-03"))
    issues = _mock_issues(mock_api, {
        "2026-09-01": {"open": [_issue("zhangsan", "2026-09-03", "2026-10-08T01:00:00Z"),
                                _issue("lisi", "2026-09-04", "2026-10-09T01:00:00Z")], "openTotal": 250, "days": 400, "people": 40},
        "2026-10-01": {"all": 1}})
    closed_setup = _mock_setup(mock_api, "2026-08", [])
    _mock_setup(mock_api, "2026-09", [_setup_row("e1", 0), _setup_row("e2", "NoAssignment"), _setup_row("e1", 7)])
    _mock_readiness(mock_api, "2026-09", unreviewed=4)
    _mock_setup(mock_api, "2026-10", [])
    unbound = _mock_unbound(mock_api, 12, ["acc1", "acc2"])

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    s = out.structured
    assert s["periods"] == ["2026-09", "2026-10"] and s["incomplete"] is False and "total" not in s
    assert s["issues"]["count"] == 400 and s["issues"]["items"] == [
        {"period": "2026-09", "people": 40, "days": 400, "makeupDays": 250, "earliestDeadline": "10/8"}]
    assert s["setup"]["count"] == 2 and len(s["setup"]["items"]) == 3 and s["unbound"]["count"] == 12
    # 2026-09：配置改过 + 已结束未封账；2026-10 还在进行中，打卡只导到 10-03 不算待办
    assert s["reminders"]["count"] == 2 and {r["period"] for r in s["reminders"]["items"]} == {"2026-09"}
    assert s["inProgress"] == [{"period": "2026-10", "issueDays": 1}]
    # 已封账的周期不查
    assert not closed_setup.called
    # 进行中的 10 月只取总天数，不取可补那一页
    assert {c.request.url.params["From"] for c in issues.calls} == {"2026-09-01", "2026-10-01"}
    open_page = [c.request.url.params for c in issues.calls if c.request.url.params.get("Status") == "Open"]
    assert len(open_page) == 1 and open_page[0]["From"] == "2026-09-01" and open_page[0]["Reviewed"] == "false" and open_page[0]["MaxResultCount"] == "200"
    assert unbound.calls.last.request.url.params["Status"] == "0"


async def test_issue_line_per_ended_period_with_deadline(mock_api):
    _mock_periods(mock_api, AUG, SEP)
    _mock_workbench(mock_api, AUG)
    _mock_workbench(mock_api, SEP)
    _mock_issues(mock_api, {
        "2026-08-01": {"open": [_issue("never", "2026-08-01", "9999-12-31T23:59:59.9999999"),
                                _issue("late", "2026-08-02", "2026-10-20T01:00:00Z"),
                                _issue("soon", "2026-08-05", "2026-10-08T01:00:00Z", flags="Late, Absent")], "days": 9, "people": 5},
        "2026-09-01": {"open": [_issue("never", "2026-09-01", None)], "days": 3, "people": 2}})
    _mock_setup(mock_api, "2026-08", [])
    _mock_setup(mock_api, "2026-09", [])
    _mock_readiness(mock_api, "2026-08")
    _mock_readiness(mock_api, "2026-09")
    _mock_unbound(mock_api, 0, [])
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [
        {**AUG, "status": 0}, SEP]}))

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    # 8 月：最早截止取最小的有效截止日；9 月只有无限期的补卡，没有截止日；9999 哨兵不漏进文案
    assert [(i["period"], i["earliestDeadline"]) for i in out.structured["issues"]["items"]] == [("2026-08", "10/8"), ("2026-09", None)]
    assert "9999" not in out.text


async def test_in_progress_period_only_appendix_and_future_period_ignored(mock_api):
    _mock_periods(mock_api, OCT, NOV)
    _mock_workbench(mock_api, OCT)
    future_wb = mock_api.get("/api/attendance/periods/2026-11").mock(return_value=httpx.Response(200, json=NOV))
    future_setup = _mock_setup(mock_api, "2026-11", [_setup_row("e1", 0)])
    issues = _mock_issues(mock_api, {"2026-10-01": {"all": 6, "days": 4, "people": 2, "open": [_issue("a", "2026-10-02", "2026-10-20T01:00:00Z")]},
                                     "2026-11-01": {"all": 9, "days": 9, "people": 3}})
    _mock_setup(mock_api, "2026-10", [_setup_row("e1", "NoSchedule", "zhangsan"), _setup_row("e2", "NoSchedule", "lisi")])
    _mock_unbound(mock_api, 0, [])

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    s = out.structured
    # 进行中的周期异常只进附录、只取总天数；配置问题照算；没开始的周期不查
    assert s["issues"]["count"] == 0 and s["issues"]["items"] == [] and s["inProgress"] == [{"period": "2026-10", "issueDays": 6}]
    assert s["setup"]["count"] == 2 and "没有要处理的事" not in out.text
    assert len(issues.calls) == 1 and "Reviewed" not in issues.calls.last.request.url.params
    assert issues.calls.last.request.url.params["From"] == "2026-10-01"
    assert not future_wb.called and not future_setup.called


async def test_in_progress_issue_failure_omits_only_the_appendix(mock_api):
    _mock_periods(mock_api, OCT)
    _mock_workbench(mock_api, OCT)
    mock_api.get("/api/attendance/issues").mock(return_value=httpx.Response(500, json={"error": {"message": "x"}}))
    _mock_setup(mock_api, "2026-10", [])
    _mock_unbound(mock_api, 1, ["acc1"])

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    assert not out.is_error and out.structured["incomplete"] is False and out.structured["inProgress"] == []
    assert "进行中" not in out.text and "企微账号未绑定：1 个" in out.text


async def test_a_failed_call_is_reported_and_the_rest_still_counts(mock_api):
    _mock_periods(mock_api, SEP, OCT)
    _mock_workbench(mock_api, SEP, dateTo="2026-10-31")
    _mock_workbench(mock_api, OCT)
    _mock_issues(mock_api, {"2026-09-01": {"totalCount": 0, "items": []}, "2026-10-01": {"totalCount": 0, "items": []}})
    _mock_setup(mock_api, "2026-09", [], status=500)
    _mock_setup(mock_api, "2026-10", [_setup_row("e1", 3)])
    _mock_unbound(mock_api, 1, ["acc1"])

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    s = out.structured
    assert out.is_error is False and s["incomplete"] is True
    assert s["setup"]["count"] == 1 and s["unbound"]["count"] == 1
    assert "另有 1 类没取到" in out.text
    assert "2026-09 没取到：后端暂时不可用" in out.text and "Attendance:" not in out.text


async def test_partial_failure_no_total(mock_api):
    _mock_periods(mock_api, AUG, SEP)
    _mock_workbench(mock_api, AUG)
    _mock_workbench(mock_api, SEP)
    _mock_issues(mock_api, {"2026-08-01": {}, "2026-09-01": {"days": 3, "people": 2}})
    mock_api.get("/api/attendance/issues").mock(side_effect=lambda req: httpx.Response(
        500, json={"error": {"code": "Attendance:010399", "message": "后端暂时不可用"}}) if req.url.params["From"] == "2026-08-01"
        else httpx.Response(200, json={"totalCount": 3, "items": []}))
    for code in ("2026-08", "2026-09"):
        _mock_setup(mock_api, code, [])
        _mock_readiness(mock_api, code)
    _mock_unbound(mock_api, 0, [])
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [{**AUG, "status": 0}, SEP]}))

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    conclusion = out.text.split("② 结论")[1].split("③ 依据")[0]
    assert out.structured["incomplete"] is True and out.structured["issues"]["failed"] == [{"scope": "2026-08", "reason": "后端暂时不可用"}]
    # 8 月的异常没取到：这一行只剩提醒，且带上封账检查的未复核人数
    assert "未复核 0 人" in conclusion and "2 人 3 天" in conclusion and "另有 1 类没取到" in conclusion
    assert "共" not in conclusion and "2026-08 没取到：后端暂时不可用" in out.text and "Attendance:" not in out.text


async def test_without_open_periods_only_unbound_accounts_are_checked(mock_api):
    _mock_periods(mock_api, AUG)
    issues = _mock_issues(mock_api, {})
    closed_wb = mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=AUG))
    _mock_unbound(mock_api, 3, ["a", "b", "c"])

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    s = out.structured
    assert s["periods"] == [] and s["unbound"]["count"] == 3 and "企微账号未绑定：3 个" in out.text
    assert not issues.called and not closed_wb.called


async def test_only_actionable_period_reminders_count(mock_api):
    _mock_periods(mock_api, SEP, OCT, NOV)
    _mock_workbench(mock_api, SEP, lastRunId="r1", summarizedAtUtc="2026-10-01T01:00:00Z", importCoverage=_punch("2026-09-20"))
    _mock_workbench(mock_api, OCT, importCoverage=[{"kind": 0, "lastBatchId": None}])
    _mock_readiness(mock_api, "2026-09", status=500)
    future_wb = mock_api.get("/api/attendance/periods/2026-11").mock(return_value=httpx.Response(200, json={**NOV, "configChangedSinceLastRun": True}))
    _mock_issues(mock_api, {f"{p['dateFrom']}": {"totalCount": 0, "items": []} for p in (SEP, OCT, NOV)})
    for p in (SEP, OCT):
        _mock_setup(mock_api, p["code"], [])
    _mock_unbound(mock_api, 0, [])

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    reminders = out.structured["reminders"]
    # 已结束的 9 月：打卡只导到 09-20 + 未封账；进行中的 10 月打卡没导、没开始的 11 月都不算
    assert [(r["period"], r["kind"]) for r in reminders["items"]] == [("2026-09", "punch"), ("2026-09", "ended")]
    # 封账检查没取到：提醒照给，只是不带人数
    assert reminders["count"] == 2 and "未复核" not in out.text
    assert not future_wb.called


async def test_period_list_failure_still_reports_unbound_accounts(mock_api):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(500, json={"error": {"code": "Attendance:010399", "message": "后端暂时不可用"}}))
    _mock_unbound(mock_api, 2, ["acc1", "acc2"])

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    s = out.structured
    assert s["incomplete"] is True and s["unbound"]["count"] == 2
    assert all(s[k]["failed"] == [{"scope": "周期列表", "reason": "后端暂时不可用"}] for k in ("issues", "reminders", "setup"))
    assert "周期列表 没取到：后端暂时不可用" in out.text and "Attendance:" not in out.text


async def test_expired_token_is_not_swallowed_as_a_failed_cell(mock_api):
    _mock_periods(mock_api, OCT)
    _mock_workbench(mock_api, OCT)
    _mock_issues(mock_api, {"2026-10-01": {"totalCount": 0, "items": []}})
    _mock_setup(mock_api, "2026-10", [])
    mock_api.get("/api/attendance/wecom-accounts").mock(return_value=httpx.Response(401))

    with pytest.raises(Unauthorized):
        await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)


async def test_nothing_or_partly_fetched_never_claims_all_clear(mock_api):
    err = httpx.Response(500, json={"error": {"code": "Attendance:010399", "message": "后端暂时不可用"}})
    _mock_periods(mock_api, OCT)
    mock_api.get("/api/attendance/periods/2026-10").mock(return_value=err)
    mock_api.get("/api/attendance/issues").mock(return_value=err)
    mock_api.get("/api/attendance/periods/2026-10/setup-issues").mock(return_value=err)
    mock_api.get("/api/attendance/wecom-accounts").mock(return_value=err)

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    assert out.is_error and "没取到" in out.text
    assert "没有要处理的事" not in out.text and "Attendance:" not in out.text

    # 取到的部分里什么都没有、另有一类没取到：也不能说没有待办
    _mock_workbench(mock_api, OCT)
    _mock_issues(mock_api, {"2026-10-01": {"totalCount": 0, "items": []}})
    _mock_setup(mock_api, "2026-10", [], status=500)
    _mock_unbound(mock_api, 0, [])

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    assert not out.is_error and "另有 1 类没取到" in out.text and "没有要处理的事" not in out.text


async def test_setup_issues_count_each_person_and_type_once_across_periods(mock_api):
    _mock_periods(mock_api, SEP, OCT, NOV)
    _mock_workbench(mock_api, SEP, dateTo="2026-10-31")
    _mock_workbench(mock_api, OCT)
    _mock_issues(mock_api, {p["dateFrom"]: {"totalCount": 0, "items": []} for p in (SEP, OCT, NOV)})
    _mock_setup(mock_api, "2026-09", [_setup_row("e1", 3, "zhangsan"), _setup_row("e2", 11, "pending"), _setup_row("e3", 6, "wx1")])
    _mock_setup(mock_api, "2026-10", [_setup_row("e1", "NoSchedule", "zhangsan"), _setup_row("e1", 0, "zhangsan"),
                                      _setup_row("e3", "AssignmentRuleMismatch", "wx1"), _setup_row("e4", 6, "wx2")])
    future_setup = mock_api.get("/api/attendance/periods/2026-11/setup-issues").mock(return_value=httpx.Response(200, json={"items": []}))
    _mock_unbound(mock_api, 0, [])

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    s = out.structured
    # zhangsan 缺排班两个周期只算一次；暂存行一类归未绑定账号；企微规则不一致另列，不计入待办
    assert s["setup"]["count"] == 1 and len(s["setup"]["items"]) == 2
    assert [(i["account"], i["type"], i["periods"]) for i in s["setup"]["items"]] == [
        ("zhangsan", "无分配", ["2026-10"]), ("zhangsan", "缺排班", ["2026-09", "2026-10"])]
    assert s["wecomSide"] == {"count": 2, "accounts": ["wx1", "wx2"]}
    assert not future_setup.called


async def test_backend_requests_in_flight_never_exceed_the_cap():
    import asyncio

    inflight = peak = 0

    async def call(result):
        nonlocal inflight, peak
        inflight += 1
        peak = max(peak, inflight)
        await asyncio.sleep(0.01)
        inflight -= 1
        return result

    periods = [{"code": f"2026-{m:02d}", "dateFrom": f"2026-{m:02d}-01", "dateTo": f"2026-{m:02d}-28", "status": 0} for m in range(1, 10)]

    class Api:
        def list_periods(self, token): return call(periods)
        def list_issues(self, token, **kw): return call({"totalCount": 0, "items": []})
        def list_issue_summaries(self, token, **kw): return call({"totalCount": 0, "items": []})
        def get_period(self, token, code): return call({"code": code, "dateTo": "2026-12-31"})
        def list_setup_issues(self, token, code, **kw): return call({"items": []})
        def list_unbound_accounts(self, token, **kw): return call({"totalCount": 0, "items": []})
        def get_close_readiness(self, token, code): return call({"unreviewedEmployees": 0})

    out = await todos.run(Api(), "tok", {}, today=TODAY, now=NOW)
    assert not out.is_error and len(out.structured["periods"]) == 9
    assert peak == todos._CONCURRENCY


DEPTS = [{"id": "d0", "name": "公司", "parentId": None}, {"id": "d1", "name": "生产部", "parentId": "d0"}, {"id": "d2", "name": "行政", "parentId": "d0"}]


def _mock_departments(mock_api):
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": DEPTS}))


async def test_department_narrows_issues_and_setup_but_not_accounts_or_reminders(mock_api):
    _mock_departments(mock_api)
    _mock_periods(mock_api, SEP)
    _mock_workbench(mock_api, SEP, dateTo="2026-09-30", configChangedSinceLastRun=True, configChangedAtUtc="2026-10-02T03:00:00Z")
    issues = _mock_issues(mock_api, {"2026-09-01": {"open": [_issue("zhangsan", "2026-09-03", "2026-10-08T01:00:00Z")], "days": 3, "people": 1}})
    setup = _mock_setup(mock_api, "2026-09", [_setup_row("e1", 0)])
    _mock_readiness(mock_api, "2026-09")
    unbound = _mock_unbound(mock_api, 5, ["acc1"])

    out = await todos.run(HrcApi(BASE), "tok", {"department": "生产部"}, today=TODAY, now=NOW)

    assert all(c.request.url.params["DepartmentId"] == "d1" for c in issues.calls)
    assert setup.calls.last.request.url.params["DepartmentId"] == "d1"
    assert "DepartmentId" not in unbound.calls.last.request.url.params
    s = out.structured
    assert s["issues"]["count"] == 3 and s["setup"]["count"] == 1 and s["unbound"]["count"] == 5
    assert {r["period"] for r in s["reminders"]["items"]} == {"2026-09"}
    assert s["department"] == "生产部"


async def test_unknown_department_is_reported_with_candidates_and_nothing_else_is_fetched(mock_api):
    _mock_departments(mock_api)
    periods = mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [SEP]}))

    out = await todos.run(HrcApi(BASE), "tok", {"department": "生产"}, today=TODAY, now=NOW)

    assert out.is_error and "生产部" in out.text and not periods.called


async def test_issue_fetch_failed_period_still_shows_its_reminders_with_unreviewed_people(mock_api):
    _mock_periods(mock_api, SEP)
    _mock_workbench(mock_api, SEP, configChangedSinceLastRun=True, configChangedAtUtc="2026-10-02T03:00:00Z",
                    lastRunId="r1", summarizedAtUtc="2026-10-01T01:00:00Z", importCoverage=_punch("2026-09-30"))
    mock_api.get("/api/attendance/issues").mock(return_value=httpx.Response(500, json={"error": {"message": "x"}}))
    mock_api.get("/api/attendance/issues/by-employee").mock(return_value=httpx.Response(500, json={"error": {"message": "x"}}))
    _mock_setup(mock_api, "2026-09", [])
    _mock_readiness(mock_api, "2026-09", unreviewed=2)
    _mock_unbound(mock_api, 0, [])

    out = await todos.run(HrcApi(BASE), "tok", {}, today=TODAY, now=NOW)

    conclusion = out.text.split("② 结论")[1].split("③ 依据")[0]
    assert "可能已过时" in conclusion and "未复核 2 人" in conclusion
    assert "异常待复核" not in conclusion and out.structured["incomplete"] is True
