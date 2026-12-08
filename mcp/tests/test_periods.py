from datetime import date

from hrc_mcp.periods import affected_months, months_in_range, parse_periods

RAW = [
    {"code": "2026-06", "dateFrom": "2026-06-01", "dateTo": "2026-06-30", "status": 1, "summarizedAtUtc": "2026-07-02T01:00:00Z", "summarizedEmployees": 300},
    {"code": "2026-07", "dateFrom": "2026-07-01", "dateTo": "2026-07-31", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0},
    {"code": "2026-08", "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "status": "Reopened", "summarizedAtUtc": "2026-09-01T01:00:00Z", "summarizedEmployees": 310},
]


def test_affected_months_splits_open_and_closed_and_counts_people_days():
    ps = parse_periods(RAW)
    assert [p.closed for p in ps] == [True, False, False]  # 状态有数字与名字两种序列化
    spans = [("a", date(2026, 6, 20), date(2026, 7, 10)), ("b", date(2026, 7, 30), None)]
    out = affected_months(spans, ps)
    assert out.closed == ["2026-06"]
    assert [(m.code, m.employees, m.days) for m in out.open] == [("2026-07", 2, 12), ("2026-08", 1, 31)]

    ranged = months_in_range(date(2026, 6, 15), date(2026, 8, 3), ps)
    assert [m.code for m in ranged.open] == ["2026-07", "2026-08"] and ranged.closed == ["2026-06"]
    assert all(m.employees == 0 and m.days == 0 for m in ranged.open)


def test_unfinished_period_is_not_stale_for_days_that_have_not_happened():
    from hrc_mcp.periods import stale_reasons
    wb = {"dateTo": "2026-10-31", "uncalculatedDays": 40}
    assert stale_reasons(wb, today=date(2026, 10, 4)) == []
    assert any("没核算" in r for r in stale_reasons(wb, today=date(2026, 11, 2)))
    assert stale_reasons({"uncalculatedDays": 3}, today=date(2026, 11, 2)) == []


def test_only_unsummarized_note_does_not_ask_for_recalculation():
    from hrc_mcp.periods import stale_action, stale_reasons
    rs = stale_reasons({"lastRunId": "r1", "summarizedAtUtc": None}, today=date(2026, 10, 4))
    assert "重算" not in stale_action(rs) and "汇总" in stale_action(rs)
    assert "重算" in stale_action(["上次重算之后又导入过数据"])


_COMPLETENESS_WB = {
    "code": "2026-08", "status": 0, "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "lastRunId": "r1", "summarizedAtUtc": "2026-09-01T01:00:00Z",
    "configChangedSinceLastRun": True, "configChangedAtUtc": "2026-09-05T03:00:00Z",
    "importCoverage": [
        {"kind": "Punch", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-31", "lastBatchId": "b1", "skippedNotInRoster": 0},
        {"kind": "Leave", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-31", "lastBatchId": "b2", "skippedNotInRoster": 0},
        {"kind": "Schedule", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-20", "lastBatchId": "b3", "skippedNotInRoster": 0}]}


async def test_data_completeness_matches_period_status(mock_api):
    import httpx

    from hrc_mcp.backend import HrcApi
    from hrc_mcp.periods import data_completeness
    from hrc_mcp.tools import period_status
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=_COMPLETENESS_WB))
    mock_api.get("/api/attendance/periods/2026-08/close-readiness").mock(return_value=httpx.Response(403, json={}))
    today = date(2026, 9, 10)

    out = await period_status.run(HrcApi("http://host:8080"), "tok", {"period": "2026-08"}, today=today)
    dc = data_completeness(_COMPLETENESS_WB, today)

    assert dc["importCoverage"] == out.structured["importCoverage"]
    assert (dc["stale"], dc["staleReasons"]) == (out.structured["stale"], out.structured["staleReasons"])
    assert dc["stale"] is True
    closed = data_completeness({**_COMPLETENESS_WB, "status": 1}, today)
    assert closed["stale"] is False and closed["staleReasons"]


def test_completeness_text_only_lists_hinted_rows():
    from hrc_mcp.periods import completeness_text, data_completeness, import_hints
    today = date(2026, 9, 10)
    text = completeness_text(data_completeness({**_COMPLETENESS_WB, "configChangedSinceLastRun": False}, today))
    assert "排班" in text and "没覆盖整个周期" in text and "打卡" not in text and "请假" not in text

    stale = completeness_text(data_completeness(_COMPLETENESS_WB, today))
    # 过时原因写在最前
    assert stale.index("数字可能已过时") < stale.index("排班")

    # 周期已结束，请假导出区间恰好是本周期、导入紧挨周期结束：这些都不是齐备度提示
    leave = {"kind": "Leave", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-31", "lastBatchId": "b2",
             "lastBatchAtUtc": "2026-09-01T02:00:00Z", "skippedNotInRoster": 0}
    clean = data_completeness({**_COMPLETENESS_WB, "configChangedSinceLastRun": False, "importCoverage": [_COMPLETENESS_WB["importCoverage"][0], leave]}, today)
    assert completeness_text(clean) is None and import_hints(clean) == []
    assert "没取到" in completeness_text(None)


def test_import_hints_name_the_kind_with_each_hint():
    from hrc_mcp.periods import data_completeness, import_hints
    wb = {**_COMPLETENESS_WB, "importCoverage": [*_COMPLETENESS_WB["importCoverage"],
                                                 {"kind": "Outing", "lastBatchId": None},
                                                 {"kind": "Makeup", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-31", "lastBatchId": "b4", "skippedNotInRoster": 3}]}
    hints = import_hints(data_completeness(wb, date(2026, 9, 10)))
    assert len(hints) == 3 and hints[0].startswith("排班") and hints[1].startswith("外出") and hints[2].startswith("补卡 3 行")


_OCTOBER = {"code": "2026-10", "status": 0, "dateFrom": "2026-10-01", "dateTo": "2026-10-31",
            "importCoverage": [
                {"kind": "Punch", "coveredFrom": "2026-10-01", "coveredThrough": "2026-10-06", "lastBatchId": "b1", "skippedNotInRoster": 0},
                {"kind": "Leave", "coveredFrom": "2026-10-01", "coveredThrough": "2026-10-03", "lastBatchId": "b2", "skippedNotInRoster": 0}]}


def test_in_progress_period_reports_only_skipped_rows():
    from hrc_mcp.periods import completeness_text, data_completeness, import_hints
    short = data_completeness(_OCTOBER, date(2026, 10, 7))
    assert short["inProgress"] is True
    assert completeness_text(short) is None and import_hints(short) == []

    wb = {**_OCTOBER, "importCoverage": [{**_OCTOBER["importCoverage"][0], "skippedNotInRoster": 2}, _OCTOBER["importCoverage"][1]]}
    [hint] = import_hints(data_completeness(wb, date(2026, 10, 7)))
    assert hint.startswith("打卡 2 行")


def test_not_started_period_has_nothing_to_import_yet():
    from hrc_mcp.periods import completeness_text, data_completeness, import_hints
    wb = {**_OCTOBER, "importCoverage": [{"kind": k, "lastBatchId": None} for k in ("Punch", "Leave", "Schedule")]}
    dc = data_completeness(wb, date(2026, 9, 20))
    assert dc["started"] is False and dc["inProgress"] is False
    assert completeness_text(dc) is None and import_hints(dc) == []
