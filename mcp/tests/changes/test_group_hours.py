import json

import httpx
import pytest

from hrc_mcp.backend import BackendError, HrcApi
from hrc_mcp.changes import group_hours
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import preview_change

from .test_group_setup import BASE, GROUP, SHIFT_IMPACT, SHIFTS

OTHER = {**GROUP, "id": "g2", "code": "G2", "name": "质检组", "shiftMatch": None, "versions": [{"effectiveFrom": None, "name": "质检组"}]}
HOURS = {"start": "09:00", "end": "18:00", "shift": "白班"}
NEW = {"new_shift_code": "D9", "new_shift_name": "九点班"}


@pytest.fixture
def api(mock_api):
    mock_api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json={"standardWorkdayMinutes": 540}))
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": []}))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"items": SHIFTS, "totalCount": 3}))
    for path in ("", "/version"):
        mock_api.get(f"/api/attendance/shifts/s1{path}").mock(return_value=httpx.Response(200, json=SHIFTS[0]))
    mock_api.shift_preview = mock_api.post("/api/attendance/shifts/s1/update/preview").mock(return_value=httpx.Response(200, json=SHIFT_IMPACT))
    mock_api.group_preview = mock_api.post("/api/attendance/attendance-groups/g1/update/preview").mock(return_value=httpx.Response(200, json=SHIFT_IMPACT))
    _groups(mock_api, GROUP)
    return mock_api


def _groups(api, *groups):
    api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": list(groups), "totalCount": len(groups)}))
    for g in groups:
        for path in ("", "/version"):
            api.get(f"/api/attendance/attendance-groups/{g['id']}{path}").mock(return_value=httpx.Response(200, json=g))


async def _run(**p):
    preview_change.STORE = PreviewStore()
    params = {"group": "装配组", "effective_from": "2099-12-07", **HOURS, **p}
    return await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "group_hours_update", "params": {k: v for k, v in params.items() if v is not None}})


async def test_group_hours_become_a_new_version_of_its_shift(api):
    out = await _run()
    body = json.loads(api.shift_preview.calls.last.request.content)
    assert (body["effectiveFrom"], body["undatedVersion"]) == ("2099-12-07", False)
    assert [(s["start"], s["end"]) for s in body["segments"]] == [("09:00:00", "18:00:00")]
    assert body["lateToleranceMinutes"] == 10 and "previewToken" in out.structured


@pytest.mark.parametrize("p", [{"effective_from": None}, {"end": None}, {"start": None}, {"shift": None}, {"start": None, "end": None},
                               {"scope": "随便"}, {"changes": {"unknown": 1}}])
async def test_missing_decisions_are_asked_not_guessed(api, p):
    out = await _run(**p)
    assert "previewToken" not in out.structured and not api.shift_preview.called


async def test_shared_shift_needs_hr_to_choose_the_scope(api):
    _groups(api, GROUP, OTHER)
    asked = await _run()
    assert "质检组" in asked.text and "previewToken" not in asked.structured
    agreed = await _run(scope=group_hours.SCOPE_ALL)
    assert "质检组" in agreed.text and "previewToken" in agreed.structured


async def test_stale_shift_values_are_pointed_out(api):
    assert "会算成加班" in (await _run()).text
    assert "会算成加班" not in (await _run(changes={"overtime_start_time": "18:30"})).text


async def test_start_outside_the_match_window_is_pointed_out(api):
    assert "按打卡匹配" in (await _run(start="18:30", end="次日03:30", changes={"overtime_start_time": "次日04:00"})).text


async def _only(api):
    _groups(api, GROUP, OTHER)
    return await group_hours.preview_group_hours(HrcApi(BASE), "tok", {"group": "装配组", "effective_from": "2099-12-07", **HOURS, "scope": group_hours.SCOPE_ONE, **NEW}, [])


async def test_only_this_group_gets_a_new_shift_in_a_new_group_version(api):
    preview = await _only(api)
    created = api.post("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"id": "s9", "name": "九点班"}))
    saved = api.put("/api/attendance/attendance-groups/g1").mock(return_value=httpx.Response(200, json=GROUP))
    await group_hours.execute_group_hours(HrcApi(BASE), "tok", preview.payload)
    shift, group = (json.loads(r.calls.last.request.content) for r in (created, saved))
    assert (shift["code"], shift["segments"][0]["start"], shift["overtimeStartTime"]) == ("D9", "09:00:00", "17:30:00")
    assert group["effectiveFrom"] == "2099-12-07" and group["workPattern"]["shiftId"] == "s9"
    assert [c["shiftId"] for c in group["shiftMatch"]["candidates"]] == ["s9", "s2"]
    assert not api.shift_preview.called


async def test_group_failure_after_the_shift_was_created_is_reported(api):
    preview = await _only(api)
    api.post("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"id": "s9", "name": "九点班"}))
    api.put("/api/attendance/attendance-groups/g1").mock(return_value=httpx.Response(403, json={"error": {"message": "没有权限"}}))
    with pytest.raises(BackendError) as err:
        await group_hours.execute_group_hours(HrcApi(BASE), "tok", preview.payload)
    assert "九点班" in err.value.message and "仍用原班次" in err.value.message


async def test_only_this_group_needs_a_name_for_the_new_shift(api):
    _groups(api, GROUP, OTHER)
    out = await _run(scope=group_hours.SCOPE_ONE)
    assert "previewToken" not in out.structured and not api.group_preview.called


async def test_old_hours_left_in_the_shift_name_are_pointed_out(api):
    named = {**SHIFTS[0], "name": "白班 08:00-17:00"}
    api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"items": [named, *SHIFTS[1:]], "totalCount": 3}))
    for path in ("", "/version"):
        api.get(f"/api/attendance/shifts/s1{path}").mock(return_value=httpx.Response(200, json=named))
    assert "名称不会自动改" in (await _run(shift=named["name"])).text


async def test_breaks_left_unchanged_are_pointed_out_and_kept(api):
    breaks = [{"start": "10:00:00", "end": "10:10:00"}]
    for path in ("", "/version"):
        api.get(f"/api/attendance/shifts/s1{path}").mock(return_value=httpx.Response(200, json={**SHIFTS[0], "restBreaks": breaks}))
    out = await _run()
    assert "班内休息 10:00~10:10" in out.text
    assert json.loads(api.shift_preview.calls.last.request.content)["restBreaks"] == breaks
