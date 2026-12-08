import time

import httpx
import pytest
import jwt

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import get_bulk_import
from tests.test_bulk import task

BASE = "http://host:8080"


def tok(sub="u1"):
    return jwt.encode({"sub": sub, "exp": int(time.time()) + 3600}, "k" * 32, algorithm="HS256")


def setup():
    get_bulk_import.RESOURCE_URL = "https://hr.example/mcp"


async def test_defaults_to_the_active_task_and_shows_its_preview(mock_api):
    setup()
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(200, json=task()))

    out = await get_bulk_import.run(HrcApi(BASE), tok(), {})

    assert out.structured["status"] == "待确认" and out.structured["taskId"] == "t1"
    assert "bulk_import_start" in out.text
    assert "https://hr.example/imports/bulk/t1" in out.text


async def test_still_recognising_says_wait(mock_api):
    setup()
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(200, json=task(status=0)))

    out = await get_bulk_import.run(HrcApi(BASE), tok(), {})

    assert "bulk_import_start" not in out.text


async def test_falls_back_to_my_latest_task(mock_api):
    setup()
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(204))
    mock_api.get("/api/attendance/bulk-imports").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "t9", "creatorId": "someone-else", "creationTime": "2026-10-04T02:00:00Z"},
        {"id": "t1", "creatorId": "u1", "creationTime": "2026-10-03T02:00:00Z"}], "totalCount": 2}))
    mock_api.get("/api/attendance/bulk-imports/t1").mock(return_value=httpx.Response(200, json=task(status=5, periods=[])))

    out = await get_bulk_import.run(HrcApi(BASE), tok(), {})

    assert out.structured["taskId"] == "t1" and out.structured["status"] == "已完成"


async def test_completed_import_with_recalculation_running_is_not_called_finished(mock_api):
    # 实测：任务状态已完成但 9 月还在核算，回复却说「已结束；数字以各周期工作台为准」
    setup()
    t = task(status=5, periods=[{"periodCode": "2026-09", "runId": "r9", "runStatus": 1, "skip": None}])
    mock_api.get("/api/attendance/bulk-imports/t1").mock(return_value=httpx.Response(200, json=t))
    mock_api.get("/api/attendance/recalculation-runs/r9").mock(return_value=httpx.Response(200, json={"status": 1, "succeeded": 346, "failed": 0, "totalDays": 10290}))

    out = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1"})

    assert "346/10290" in out.text and "已结束" not in out.text and "先不要据此下结论" in out.text


async def test_nothing_found_points_to_the_link_tool(mock_api):
    setup()
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(204))
    mock_api.get("/api/attendance/bulk-imports").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))

    out = await get_bulk_import.run(HrcApi(BASE), tok(), {})

    assert out.structured["outcome"] == "none" and "hrc_bulk_import" in out.text


async def test_unreadable_run_progress_keeps_the_task_answer(mock_api):
    setup()
    t = task(status=4, periods=[{"periodCode": "2026-09", "runId": "r9", "runStatus": 1, "skip": None}])
    mock_api.get("/api/attendance/bulk-imports/t1").mock(return_value=httpx.Response(200, json=t))
    mock_api.get("/api/attendance/recalculation-runs/r9").mock(return_value=httpx.Response(403, json={"error": {"code": "Volo.Authorization:010001", "message": "无权限"}}))

    out = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1"})

    assert not out.is_error and "2026-09：运行中" in out.text and "部分周期的核算进度读不到" in out.text


def _imported(t):
    t["files"][0]["items"][0]["outcome"] = 1
    return t


async def test_discarded_task_says_whether_anything_was_imported(mock_api):
    setup()
    route = mock_api.get("/api/attendance/bulk-imports/t1")

    route.mock(return_value=httpx.Response(200, json=_imported(task(status=7, periods=[]))))
    after = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1"})
    route.mock(return_value=httpx.Response(200, json=task(status=7)))
    before = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1"})

    assert "已导入" in after.text and "没有导入任何数据" not in after.text
    assert "没有导入任何数据" in before.text and "已放弃自动核算" not in before.text


async def test_stopped_task_tells_hr_to_fix_the_roster_and_get_a_new_link(mock_api):
    setup()
    mock_api.get("/api/attendance/bulk-imports/t1").mock(return_value=httpx.Response(200, json=task(status=6, stopReason="花名册导入失败：缺少列 一级部门")))

    out = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1"})

    assert "hrc_bulk_import" in out.text and "数字以各周期工作台为准" not in out.text


def _with_schedule(t, **item):
    schedule = {"id": "i9", "kind": 6, "sheet": "排班表", "executionOrder": 4, "excluded": False, "totalRows": 303, "dataFrom": "2026-06-01",
                "dataTo": "2026-09-22", "parseErrorCount": 0, "issues": [], "outcome": 0, **item}
    t["files"].append({"fileName": "例外排班表.xlsx", "recognition": 2, "items": [schedule]})
    return t


async def test_failed_schedule_rows_are_listed_in_the_trial_and_after_import(mock_api):
    # 与已有手工分配重叠的行：预览时试运行先列出来，导完后同样列出失败原因
    setup()
    overlap = {"rowNo": 4, "outcome": 0, "employeeExternalId": "a1", "message": "与现有手工分配 2026-07-01~2026-07-20 重叠"}
    trial = _with_schedule(task(), previewBatchId="b9", previewBatch={"created": 266, "updated": 0, "revoked": 0, "skipped": 0, "failed": 1, "rows": []})
    done = _with_schedule(task(status=5), batchId="b5", batch={"created": 266, "updated": 0, "revoked": 0, "skipped": 0, "failed": 1, "rows": []})
    active = mock_api.get("/api/attendance/bulk-imports/active")
    mock_api.get("/api/attendance/imports/b9").mock(return_value=httpx.Response(200, json={"id": "b9", "failed": 1, "rows": [overlap]}))
    mock_api.get("/api/attendance/imports/b5").mock(return_value=httpx.Response(200, json={"id": "b5", "failed": 1, "rows": [overlap]}))

    active.mock(return_value=httpx.Response(200, json=trial))
    before = await get_bulk_import.run(HrcApi(BASE), tok(), {})
    active.mock(return_value=httpx.Response(200, json=done))
    after = await get_bulk_import.run(HrcApi(BASE), tok(), {})

    for out in (before, after):
        assert "失败 1 行" in out.text and "第 4 行（a1）" in out.text


@pytest.fixture
def no_sleep(monkeypatch):
    get_bulk_import._WAITED.clear()
    sleeps = []

    async def fake_sleep(seconds):
        sleeps.append(seconds)
    monkeypatch.setattr(get_bulk_import, "_sleep", fake_sleep)
    yield sleeps
    get_bulk_import._WAITED.clear()


async def test_waiting_returns_as_soon_as_the_recalculation_finishes(mock_api, no_sleep):
    setup()
    running = task(status=5, periods=[{"periodCode": "2026-09", "runId": "r9", "runStatus": 1, "skip": None}])
    done = task(status=5, periods=[{"periodCode": "2026-09", "runId": "r9", "runStatus": 2, "skip": None}])
    route = mock_api.get("/api/attendance/bulk-imports/t1").mock(side_effect=[
        httpx.Response(200, json=running), httpx.Response(200, json=running), httpx.Response(200, json=done)])

    out = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1", "wait_seconds": 50})

    assert route.call_count == 3 and len(no_sleep) == 2
    assert out.structured["settled"] is True and out.structured["status"] == "已完成"


async def test_waiting_stops_after_five_minutes_per_task(mock_api, no_sleep):
    setup()
    get_bulk_import._WAITED["t1"] = time.monotonic() - get_bulk_import.WAIT_BUDGET_SECONDS - 1
    mock_api.get("/api/attendance/bulk-imports/t1").mock(return_value=httpx.Response(200, json=task(status=2)))

    out = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1", "wait_seconds": 50})

    assert no_sleep == [] and out.structured["waitLeftSeconds"] == 0


async def test_wait_seconds_out_of_range_is_refused(mock_api):
    out = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1", "wait_seconds": 51})
    assert out.is_error and "wait_seconds" in out.text


async def test_card_finds_the_task_its_upload_link_created(mock_api):
    # 宿主重建卡片时，卡片凭链接找回已经传好的任务，而不是又显示待上传
    from hrc_mcp.upload_store import UploadEntry, UploadStore
    setup()
    get_bulk_import.UPLOADS = store = UploadStore()
    used = store.issue(UploadEntry("u1", "HR 甲", None, "tok", "2026-09", time.time() + 600))
    fresh = store.issue(UploadEntry("u1", "HR 甲", None, "tok", "2026-09", time.time() + 600))
    store.consume(used, "t1")
    mock_api.get("/api/attendance/bulk-imports/t1").mock(return_value=httpx.Response(200, json=task()))

    found = await get_bulk_import.run(HrcApi(BASE), tok(), {"upload_link": f"https://hr.example/mcp/upload/{used}"})
    waiting = await get_bulk_import.run(HrcApi(BASE), tok(), {"upload_link": f"https://hr.example/mcp/upload/{fresh}"})
    gone = await get_bulk_import.run(HrcApi(BASE), tok(), {"upload_link": "https://hr.example/mcp/upload/nope"})
    other = await get_bulk_import.run(HrcApi(BASE), tok("u2"), {"upload_link": f"https://hr.example/mcp/upload/{used}"})

    assert found.structured["taskId"] == "t1" and found.structured["status"] == "待确认"
    assert waiting.structured["outcome"] == "awaiting_upload"
    assert gone.structured["outcome"] == "link_gone" and other.structured["outcome"] == "link_gone"


async def test_card_clients_get_a_short_answer_until_there_is_a_result(mock_api):
    # 卡片已画出预览与进度：给助手的话只留结论；要文字版或导入出了结果时照旧全文
    setup()
    mock_api.get("/api/attendance/bulk-imports/t1").mock(side_effect=[
        httpx.Response(200, json=task()), httpx.Response(200, json=task()), httpx.Response(200, json=task(status=5, periods=[]))])

    preview = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1"})
    wanted_text = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1", "text": True})
    done = await get_bulk_import.run(HrcApi(BASE), tok(), {"task_id": "t1"})

    assert "周期预估" not in preview.app_text and "周期预估" in preview.text and "text=true" in preview.app_text
    assert wanted_text.app_text is None and done.app_text is None
