from datetime import date

import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import period_status

BASE = "http://host:8080"
PERIODS = [
    {"code": "2026-07", "dateFrom": "2026-07-01", "dateTo": "2026-07-31", "status": 1, "summarizedAtUtc": "2026-08-02T01:00:00Z", "summarizedEmployees": 300},
    {"code": "2026-08", "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "status": 0, "summarizedAtUtc": "2026-09-01T01:00:00Z", "summarizedEmployees": 310},
]
WORKBENCH = {**PERIODS[1], "lastRunId": "r1", "lastRunStatus": 2, "lastRunSucceeded": 9000, "lastRunFailed": 0, "lastRunTotalDays": 9000,
             "scheduledEmployees": 320, "uncalculatedDays": 0, "issueDays": 40, "issueEmployees": 25,
             "configChangedAtUtc": "2026-09-05T03:00:00Z", "configChangedSinceLastRun": True, "importedSinceLastRun": False,
             "setupIssues": {"NoAssignment": 3, "RuleConflict": 2}}
READY = {"code": "2026-08", "canClose": True, "blockers": [], "uncalculatedDays": 0, "unreviewedEmployees": 3, "setupIssueCount": 0,
         "configChangedSinceLastRun": False, "importedSinceLastRun": False}
FRESH = {**WORKBENCH, "configChangedSinceLastRun": False, "setupIssues": {}}
ALL_SETUP_KEYS = ["NoAssignment", "UnknownRuleName", "AssignmentGap", "NoSchedule", "ScheduleBlocked", "ScheduleStale", "AssignmentRuleMismatch",
                  "RuleConflict", "LeftWithoutLeaveDate", "RosterGroupUnmatched", "NotInRoster", "UnboundAccountSkipped", "PunchAfterLeave"]


def _mock_detail(mock_api, wb: dict, readiness: dict | None = None, code: str = "2026-08"):
    mock_api.get(f"/api/attendance/periods/{code}").mock(return_value=httpx.Response(200, json=wb))
    mock_api.get(f"/api/attendance/periods/{code}/close-readiness").mock(
        return_value=httpx.Response(200, json=readiness) if readiness else httpx.Response(403, json={}))


async def test_overview_lists_every_period_with_status(mock_api):
    future = {"code": "2999-01", "dateFrom": "2999-01-01", "dateTo": "2999-01-31", "status": 0}
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [*PERIODS, future]}))

    out = await period_status.run(HrcApi(BASE), "tok", {}, today=date(2026, 10, 5))

    assert [p["code"] for p in out.structured["periods"]] == ["2026-07", "2026-08", "2999-01"]
    assert out.structured["periods"][0]["status"] == "已封账"
    assert [p["started"] for p in out.structured["periods"]] == [True, True, False]


async def test_detail_flags_stale_numbers_and_setup_issues(mock_api):
    _mock_detail(mock_api, WORKBENCH)

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    s = out.structured
    assert s["code"] == "2026-08" and s["closed"] is False and s["stale"] is True
    assert "配置" in s["staleReasons"][0]
    assert s["setupIssues"] == {"无分配": 3, "规则冲突": 2}
    assert "hrc_recalculate" in out.text


async def test_unknown_period_is_said_plainly(mock_api):
    mock_api.get("/api/attendance/periods/2031-01").mock(return_value=httpx.Response(404, json={"error": {"code": None, "message": "周期不存在"}}))

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2031-01"})

    assert out.is_error is True and "2031-01" in out.text


async def test_detail_reports_import_coverage_and_hides_retired_kinds_without_batch(mock_api):
    wb = {**WORKBENCH, "importCoverage": [
        {"kind": 0, "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-31", "lastBatchId": "b1", "skippedNotInRoster": 0},
        {"kind": "Leave", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-20", "lastBatchId": "b2", "skippedNotInRoster": 6},
        {"kind": 3, "coveredFrom": None, "coveredThrough": None, "lastBatchId": None, "skippedNotInRoster": 0},
        {"kind": 8, "coveredFrom": None, "coveredThrough": None, "lastBatchId": None, "skippedNotInRoster": 0},
        {"kind": 7, "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-31", "lastBatchId": "b9", "skippedNotInRoster": 0}]}
    _mock_detail(mock_api, wb)

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    cov = {c["kind"]: c for c in out.structured["importCoverage"]}
    assert cov["打卡"]["coverage"] == "2026-08-01～2026-08-31" and cov["打卡"]["hints"] == []
    assert "没覆盖整个周期" in cov["请假"]["coverage"] and "6 行" in cov["请假"]["hints"][0]
    assert cov["出差"]["coverage"] == "没导过"
    assert "企微标签" not in cov and "企微标签" not in out.text
    assert "离职记录" in cov


async def test_ready_period_points_unreviewed_people_at_confirming(mock_api):
    _mock_detail(mock_api, FRESH, READY)

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    assert out.structured["closeReadiness"] == {"canClose": True, "blockers": [], "unreviewedEmployees": 3,
                                                       "shiftMismatchPendingEmployees": 0, "shiftMismatchPendingDays": 0}
    assert out.structured["closeCheck"] == "checked"
    assert "复核 3 人" in out.text
    assert "correction_confirm" in out.text.split("④ 下一步")[1]


async def test_clean_period_with_all_zero_setup_issues_can_be_closed_without_caveats(mock_api):
    _mock_detail(mock_api, {**FRESH, "setupIssues": {k: 0 for k in ALL_SETUP_KEYS}}, {**READY, "unreviewedEmployees": 0})

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    assert "可以封账" in out.text and "建议先" not in out.text and "correction_confirm" not in out.text
    assert out.structured["setupIssues"] == {}


async def test_closable_but_stale_period_lists_what_to_do_first(mock_api):
    wb = {**WORKBENCH, "setupIssues": {**{k: 0 for k in ALL_SETUP_KEYS}, "NoAssignment": 3}}
    _mock_detail(mock_api, wb, {**READY, "unreviewedEmployees": 30})

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    todo = out.text.split("建议先")[1]
    assert todo.index("重算") < todo.index("复核 30 人") and "配置" in todo
    assert out.structured["setupIssues"] == {"无分配": 3}


async def test_period_status_lists_pending_shift_mismatch(mock_api):
    _mock_detail(mock_api, FRESH, {**READY, "unreviewedEmployees": 0, "shiftMismatchPendingEmployees": 5, "shiftMismatchPendingDays": 50})

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    assert out.structured["closeReadiness"]["canClose"] is True
    assert out.structured["closeReadiness"]["shiftMismatchPendingEmployees"] == 5 and out.structured["closeReadiness"]["shiftMismatchPendingDays"] == 50
    assert "可以封，但建议先：处理班次与打卡不符 5 人 50 天" in out.text
    assert "；班次与打卡不符待处理 5 人 50 天" in out.text


async def test_period_status_omits_pending_shift_mismatch_when_none(mock_api):
    _mock_detail(mock_api, FRESH, {**READY, "unreviewedEmployees": 0})

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    assert "班次与打卡不符" not in out.text and "可以封账" in out.text


async def test_blocked_period_names_the_blocker(mock_api):
    _mock_detail(mock_api, WORKBENCH, {**READY, "canClose": False, "blockers": [{"kind": "RecalculationRunning", "runId": "r9"}]})

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    assert out.structured["closeReadiness"]["blockers"] == ["有重算正在跑"]
    assert "暂时不能封账" in out.text


async def test_period_not_ended_says_it_cannot_be_closed_yet(mock_api):
    open_wb = {**WORKBENCH, "code": "2999-01", "dateFrom": "2999-01-01", "dateTo": "2999-01-31"}
    mock_api.get("/api/attendance/periods/2999-01").mock(return_value=httpx.Response(200, json=open_wb))

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2999-01"}, today=date(2999, 1, 15))

    assert out.is_error is False and out.structured["closeReadiness"] is None and out.structured["closeCheck"] == "not_ended"
    assert "可以封账" not in out.text and "不能封账" not in out.text


async def test_readiness_forbidden_is_said_not_swallowed(mock_api):
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=WORKBENCH))
    mock_api.get("/api/attendance/periods/2026-08/close-readiness").mock(
        return_value=httpx.Response(403, json={"error": {"code": None, "message": "无权限"}}))

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    assert out.is_error is False and out.structured["closeReadiness"] is None and out.structured["closeCheck"] == "unavailable"
    assert "没查到封账检查" in out.text
    assert "暂时不能封账" not in out.text and "可以封账" not in out.text


def _open_wb(coverage):
    return {**WORKBENCH, "code": "2999-01", "dateFrom": "2999-01-01", "dateTo": "2999-01-31", "configChangedSinceLastRun": False,
            "importCoverage": [{"kind": "Punch", **coverage}]}


async def test_unimported_punches_are_never_called_fresh(mock_api):
    mock_api.get("/api/attendance/periods/2999-01").mock(return_value=httpx.Response(200, json=_open_wb({"lastBatchId": None})))

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2999-01"}, today=date(2999, 1, 15))

    assert "数字是新的" not in out.text and "还没导" in out.text and "hrc_bulk_import" in out.text


async def test_ended_period_with_short_punch_import_is_stale_and_import_comes_before_recalculation(mock_api):
    wb = {**_open_wb({"lastBatchId": "b", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-25"}), "code": "2026-08", "dateFrom": "2026-08-01", "dateTo": "2026-08-31"}
    _mock_detail(mock_api, wb, {**READY, "unreviewedEmployees": 0})

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    assert "数字是新的" not in out.text and "只导到 2026-08-25" in out.text
    todo = out.text.split("建议先")[1]
    assert todo.index("补导打卡") < todo.index("重算")


async def test_period_in_progress_says_numbers_only_cover_imported_punches(mock_api):
    wb = _open_wb({"lastBatchId": "b", "coveredFrom": "2999-01-01", "coveredThrough": "2999-01-03"})
    mock_api.get("/api/attendance/periods/2999-01").mock(return_value=httpx.Response(200, json=wb))

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2999-01"}, today=date(2999, 1, 15))

    assert not out.structured["stale"] and "2999-01-03" in out.text


async def test_unstarted_period_is_not_flagged_for_missing_punches_or_import(mock_api):
    mock_api.get("/api/attendance/periods/2999-01").mock(return_value=httpx.Response(200, json=_open_wb({"lastBatchId": None})))

    out = await period_status.run(HrcApi(BASE), "tok", {"period": "2999-01"}, today=date(2998, 12, 20))

    assert "还没开始" in out.text and "还没导" not in out.text and "hrc_bulk_import" not in out.text
    assert not out.structured["stale"] and out.structured["staleReasons"] == []
    assert "结束后才能封账" not in out.text
