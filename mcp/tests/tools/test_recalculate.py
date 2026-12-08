import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import recalculate

BASE = "http://host:8080"
OPEN = {"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": "2026-09-20T01:00:00Z", "summarizedEmployees": 300}
CLOSED = {**OPEN, "code": "2026-08", "status": 1}
RUN_RUNNING = {"id": "run1", "status": 1, "totalDays": 900, "succeeded": 100, "failed": 0, "completedAtUtc": None, "failedItems": []}
RUN_DONE = {**RUN_RUNNING, "status": "Completed", "succeeded": 850, "skipped": 49, "failed": 1, "completedAtUtc": "2026-09-26T10:00:00Z",
            "failedItems": [{"employeeId": "e1", "employeeName": "张三", "date": "2026-09-03", "errorCode": "Attendance:010401", "message": "没有排班"}]}


async def test_recalculates_open_months_waits_for_summary_and_skips_closed_ones(mock_api, monkeypatch):
    monkeypatch.setattr(recalculate, "SLEEP_SECONDS", 0)
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=CLOSED))
    period_calls = {"n": 0}
    def period(request):
        period_calls["n"] += 1
        return httpx.Response(200, json={**OPEN, "summarizedAtUtc": "2026-09-26T10:05:00Z" if period_calls["n"] >= 3 else "2026-09-20T01:00:00Z"})
    mock_api.get("/api/attendance/periods/2026-09").mock(side_effect=period)
    mock_api.post("/api/attendance/periods/2026-09/recalculate").mock(return_value=httpx.Response(200, json=RUN_RUNNING))
    runs = iter([RUN_RUNNING, RUN_DONE, RUN_DONE])
    mock_api.get("/api/attendance/recalculation-runs/run1").mock(side_effect=lambda r: httpx.Response(200, json=next(runs)))

    out = await recalculate.run(HrcApi(BASE), "tok", {"periods": ["2026-08", "2026-09"]})

    s = out.structured
    assert [m["code"] for m in s["months"]] == ["2026-08", "2026-09"]
    assert s["months"][0]["skipped"] == "closed"
    assert s["months"][1]["runId"] == "run1" and s["months"][1]["succeeded"] == 850 and s["months"][1]["summaryRefreshed"] is True
    # 成功 + 跳过 + 失败 = 总天数，跳过的天要说明不是出错
    assert s["months"][1]["skippedDays"] == 49 and "跳过的天不是出错" in out.text
    assert "张三 2026-09-03" in out.text and "010401" not in out.text and "没有排班" not in out.text
    assert "010401" not in str(out.structured) and "没有排班" not in str(out.structured)


async def test_summary_still_pending_is_said_not_hidden(mock_api, monkeypatch):
    monkeypatch.setattr(recalculate, "SLEEP_SECONDS", 0)
    mock_api.get("/api/attendance/periods/2026-09").mock(return_value=httpx.Response(200, json=OPEN))  # 汇总时间一直早于 run 完成
    mock_api.post("/api/attendance/periods/2026-09/recalculate").mock(return_value=httpx.Response(200, json=RUN_DONE))
    mock_api.get("/api/attendance/recalculation-runs/run1").mock(return_value=httpx.Response(200, json=RUN_DONE))

    out = await recalculate.run(HrcApi(BASE), "tok", {"periods": ["2026-09"], "wait_seconds": 1})

    assert out.structured["months"][0]["summaryRefreshed"] is False and "hrc_get_period_status" in out.text


async def test_timeout_returns_the_run_id_for_a_follow_up(mock_api, monkeypatch):
    monkeypatch.setattr(recalculate, "SLEEP_SECONDS", 0)
    mock_api.get("/api/attendance/periods/2026-09").mock(return_value=httpx.Response(200, json=OPEN))
    mock_api.post("/api/attendance/periods/2026-09/recalculate").mock(return_value=httpx.Response(200, json=RUN_RUNNING))
    mock_api.get("/api/attendance/recalculation-runs/run1").mock(return_value=httpx.Response(200, json=RUN_RUNNING))

    out = await recalculate.run(HrcApi(BASE), "tok", {"periods": ["2026-09"], "wait_seconds": 1})

    assert out.structured["months"][0]["runId"] == "run1" and out.structured["months"][0]["completed"] is False
    assert "run1" in out.text


async def test_run_id_only_checks_progress(mock_api):
    mock_api.get("/api/attendance/recalculation-runs/run1").mock(return_value=httpx.Response(200, json=RUN_DONE))
    route = mock_api.post("/api/attendance/periods/2026-09/recalculate")

    out = await recalculate.run(HrcApi(BASE), "tok", {"run_id": "run1"})

    assert route.call_count == 0 and out.structured["run"]["status"] == "已完成" and "900" in out.text


async def test_summarize_only_needs_periods_and_does_not_recalculate(mock_api):
    summarize = mock_api.post("/api/attendance/periods/2026-09/summarize").mock(return_value=httpx.Response(200, json={"employees": 310, "changed": 4, "uncalculatedDays": 2}))
    recalc = mock_api.post(url__regex=r".*/recalculat.*").mock(return_value=httpx.Response(200, json={}))

    missing = await recalculate.run(HrcApi(BASE), "tok", {"summarize_only": True})
    out = await recalculate.run(HrcApi(BASE), "tok", {"periods": ["2026-09"], "summarize_only": True})

    assert missing.is_error and "periods" in missing.text
    assert summarize.call_count == 1 and not recalc.called
    assert out.structured["summaries"][0]["changed"] == 4
