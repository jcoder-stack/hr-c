import json

import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import apply_change, preview_change
from tests.test_bulk import task

BASE = "http://host:8080"
PERIODS = {"items": [{"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0}]}


def mock(mock_api, t):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json=PERIODS))
    mock_api.get(f"/api/attendance/bulk-imports/{t['id']}").mock(return_value=httpx.Response(200, json=t))
    preview_change.STORE = PreviewStore()
    apply_change.STORE = preview_change.STORE


async def preview(kind, params):
    return await preview_change.run(HrcApi(BASE), "tok", {"change_kind": kind, "params": params})


async def apply(out):
    return await apply_change.run(HrcApi(BASE), "tok", {"preview_token": out.structured["previewToken"]})


async def test_start_previews_the_plan_then_starts(mock_api):
    mock(mock_api, task())
    start = mock_api.post("/api/attendance/bulk-imports/t1/start").mock(return_value=httpx.Response(200, json={"id": "t1", "status": 2}))

    out = await preview("bulk_import_start", {"task_id": "t1"})
    assert out.structured["outcome"] == "previewed" and "不能回滚" in out.text
    done = await apply(out)

    assert start.called and "hrc_bulk_import" in done.text and "hrc_recalculate" not in done.text


async def test_start_and_discard_are_refused_with_blockers_or_in_the_wrong_state(mock_api):
    for t, kind in [(task(blockers=[2]), "bulk_import_start"), (task(status=0), "bulk_import_start"), (task(status=2), "bulk_import_discard")]:
        mock(mock_api, t)
        out = await preview(kind, {"task_id": "t1"})
        assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured


async def test_changing_month_swaps_the_ticked_period_and_never_ticks_new_ones(mock_api):
    mock(mock_api, task(recalculatePeriods=["2026-07", "2026-09"]))
    put = mock_api.put("/api/attendance/bulk-imports/t1/options").mock(return_value=httpx.Response(200, json={"id": "t1", "status": 0}))

    await apply(await preview("bulk_import_options", {"task_id": "t1", "month": "2026-08"}))
    assert json.loads(put.calls.last.request.content) == {"month": "2026-08-01", "recalculatePeriods": ["2026-07", "2026-08"]}

    mock(mock_api, task(recalculatePeriods=[]))
    await apply(await preview("bulk_import_options", {"task_id": "t1", "month": "2026-08"}))
    assert json.loads(put.calls.last.request.content)["recalculatePeriods"] == []


async def test_explicit_periods_win_and_out_of_range_ones_are_flagged(mock_api):
    mock(mock_api, task())
    put = mock_api.put("/api/attendance/bulk-imports/t1/options").mock(return_value=httpx.Response(200, json={"id": "t1", "status": 1}))

    out = await preview("bulk_import_options", {"task_id": "t1", "recalculate_periods": ["2026-09", "2026-08", "2026-12"]})
    assert "2026-12" in out.text
    await apply(out)

    assert json.loads(put.calls.last.request.content) == {"month": "2026-09-01", "recalculatePeriods": ["2026-08", "2026-09", "2026-12"]}


async def test_item_needs_a_kind_when_a_file_split_into_several(mock_api):
    mock(mock_api, task())
    out = await preview("bulk_import_item", {"task_id": "t1", "file": "考勤.xlsx", "excluded": True})
    assert out.structured["outcome"] == "unresolved" and "打卡" in out.text and "请假" in out.text

    put = mock_api.put("/api/attendance/bulk-imports/t1/items/i3").mock(return_value=httpx.Response(200, json={"id": "t1", "status": 1}))
    out = await preview("bulk_import_item", {"task_id": "t1", "file": "考勤.xlsx", "kind": "请假", "excluded": True})
    await apply(out)
    assert json.loads(put.calls.last.request.content) == {"excluded": True}


async def test_removing_the_roster_reruns_the_preview(mock_api):
    mock(mock_api, task())
    out = await preview("bulk_import_item", {"task_id": "t1", "file": "花名册.xlsx", "excluded": True})
    assert out.structured["impact"]["rosterChanged"] is True and "重跑" in out.text


async def test_preview_does_not_need_the_periods_permission(mock_api):
    mock(mock_api, task())
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(403, json={"error": {"code": "Volo.Authorization:010001"}}))

    out = await preview("bulk_import_start", {"task_id": "t1"})

    assert out.structured["outcome"] == "previewed"


async def test_malformed_options_and_item_inputs_are_refused_not_crashed(mock_api):
    mock(mock_api, task())
    out = await preview("bulk_import_options", {"task_id": "t1", "recalculate_periods": "2026-09"})
    assert out.structured["outcome"] == "refused"

    out = await preview("bulk_import_item", {"task_id": "t1", "file": "考勤.xlsx", "kind": 1, "excluded": True})
    assert out.structured["outcome"] == "refused" and "kind" in out.text


async def test_ticking_periods_flags_closed_ones_and_warns_about_the_recalculate_permission(mock_api):
    mock(mock_api, task())
    ticked = await preview("bulk_import_options", {"task_id": "t1", "recalculate_periods": ["2026-07", "2026-09"]})
    assert "2026-07 已封账" in ticked.text and "2026-09 已封账" not in ticked.text
    assert "发起重算" in ticked.text
    cleared = await preview("bulk_import_options", {"task_id": "t1", "recalculate_periods": []})
    assert "发起重算" not in cleared.text


async def test_without_task_id_the_open_task_is_used_and_its_id_is_recorded(mock_api):
    t = task()
    mock(mock_api, t)
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(200, json=t))
    start = mock_api.post("/api/attendance/bulk-imports/t1/start").mock(return_value=httpx.Response(200, json={"id": "t1", "status": 2}))

    out = await preview("bulk_import_start", {})
    assert out.structured["outcome"] == "previewed"
    # 此后未结束的任务换了，提交仍要用预览时记下的那个
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(200, json=task(id="t2")))
    await apply(out)

    assert start.called


async def test_without_task_id_and_no_open_task_is_refused_with_the_way_out(mock_api):
    mock(mock_api, task())
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(200, json=None))

    for kind, params in [("bulk_import_start", {}), ("bulk_import_options", {"month": "2026-08"}),
                         ("bulk_import_item", {"file": "考勤.xlsx", "excluded": True}), ("bulk_import_discard", {})]:
        out = await preview(kind, params)
        assert out.structured["outcome"] == "refused" and "hrc_bulk_import" in out.text and "previewToken" not in out.structured


async def test_start_with_a_roster_named_for_another_month_asks_hr_to_confirm_the_month(mock_api):
    t = task(month="2026-08-01")
    t["files"][0]["fileName"] = "2026.09考勤花名册.xlsx"
    mock(mock_api, t)

    out = await preview("bulk_import_start", {"task_id": "t1"})

    assert "月份对不上" in out.text and "不要提交" in out.text
