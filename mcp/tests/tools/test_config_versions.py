import json

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import preview_change

from .test_preview_change import BASE, GROUP, PERIODS

SHIFTS = [{"id": "s1", "code": "D", "name": "白班", "overtimeStartTime": "17:30:00"}, {"id": "s2", "code": "N", "name": "晚班"}, {"id": "s3", "code": "M", "name": "中班"}]
VERSIONED = {**GROUP, "rulesEffectiveFrom": "2026-11-01",
             "versions": [{"effectiveFrom": None, "name": "大小周考勤"}, {"effectiveFrom": "2026-11-01", "name": "大小周考勤"}]}
# 10-01 那天在用的是从一开始的那一版：补卡时限 48，与今天那一版（72）不同
OLD = {**GROUP, "makeupDeadlineHours": 48, "rulesEffectiveFrom": None, "versions": VERSIONED["versions"]}
IMPACT = {"changedFields": ["X"], "days": 3, "employees": 1, "from": "2026-11-01", "to": "2026-11-03"}
SHIFT = {"id": "s1", "code": "D", "name": "白班", "type": 0, "lateToleranceMinutes": 5, "earlyLeaveToleranceMinutes": 5, "segments": [{"index": 0, "start": "08:00:00", "end": "17:00:00"}],
         "overtimeStartTime": None, "rulesEffectiveFrom": None, "versions": [{"effectiveFrom": None, "name": "白班"}]}


def _setup(mock_api, group=VERSIONED):
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": PERIODS}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [group], "totalCount": 1}))
    mock_api.get("/api/attendance/attendance-groups/g1").mock(return_value=httpx.Response(200, json=group))
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"items": SHIFTS, "totalCount": 3}))
    mock_api.get("/api/attendance/shifts/s1").mock(return_value=httpx.Response(200, json=SHIFT))
    mock_api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json={"standardWorkdayMinutes": 540}))
    preview_change.STORE = PreviewStore()
    version = mock_api.get("/api/attendance/attendance-groups/g1/version").mock(return_value=httpx.Response(200, json=OLD))
    preview = mock_api.post("/api/attendance/attendance-groups/g1/update/preview").mock(return_value=httpx.Response(200, json=IMPACT))
    return version, preview


async def _group(params):
    return await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "attendance_group_update", "params": {"group": "大小周考勤", **params}})


def _sent(route):
    return json.loads(route.calls.last.request.content)


async def test_versioned_group_without_a_date_is_refused_listing_the_versions(mock_api):
    _, preview = _setup(mock_api)
    out = await _group({"changes": {"makeup_deadline_hours": 24}})
    assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured and not preview.called
    assert "从一开始「大小周考勤」" in out.text and "2026-11-01 起「大小周考勤」" in out.text


@pytest.mark.parametrize("effective_from, base_date, scope", [
    ("2026-12-01", "2026-12-01", "新增一版"),
    ("2026-11-01", None, "修正 2026-11-01 起的那一版"),
])
async def test_effective_date_picks_the_version_in_use_that_day(mock_api, effective_from, base_date, scope):
    version, preview = _setup(mock_api)
    out = await _group({"effective_from": effective_from, "changes": {"makeup_deadline_hours": 24}})
    sent = _sent(preview)
    assert sent["effectiveFrom"] == effective_from and sent["undatedVersion"] is False and out.structured["previewToken"]
    assert scope in out.text and out.structured["impact"]["version"]["effectiveFrom"] == effective_from
    # 今天那一版的生效日就是 11-01：修正它直接用列表里读到的那一版，不再多读一次
    assert (version.calls.last.request.url.params["date"] if version.called else None) == base_date
    assert out.structured["impact"]["fieldChanges"][0]["from"] == ("48" if base_date else "72")


async def test_undated_version_reads_the_earliest_version_and_says_so(mock_api):
    version, preview = _setup(mock_api)
    out = await _group({"undated_version": True, "changes": {"makeup_deadline_hours": 24}})
    assert version.calls.last.request.url.params["date"] == "0001-01-01"
    assert _sent(preview)["undatedVersion"] is True and _sent(preview)["effectiveFrom"] is None
    assert "到 2026-11-01 前一天" in out.text


async def test_bad_date_is_refused_before_any_backend_read(mock_api):
    version, preview = _setup(mock_api)
    out = await _group({"effective_from": "下个月", "changes": {"makeup_deadline_hours": 24}})
    assert out.structured["outcome"] == "refused" and not version.called and not preview.called


async def test_shift_match_windows_convert_next_day_and_null_turns_it_off(mock_api):
    _, preview = _setup(mock_api, GROUP)
    out = await _group({"changes": {"shift_match": [{"shift": "白班", "start": "04:30", "end": "18:00"}, {"shift": "晚班", "start": "18:00", "end": "次日04:30"},
                                                    {"shift": "中班", "start": "10:00", "end": "12:00"}]}})
    candidates = _sent(preview)["shiftMatch"]["candidates"]
    assert [c["windowEnd"] for c in candidates] == ["18:00:00", "1.04:30:00", "12:00:00"] and out.structured["previewToken"]
    assert "中班 10:00–12:00" in out.structured["impact"]["fieldChanges"][0]["to"]
    out = await _group({"changes": {"shift_match": None}})
    assert _sent(preview)["shiftMatch"] is None and out.structured["impact"]["fieldChanges"][0]["to"].startswith("关")


@pytest.mark.parametrize("changes", [
    {"shift_match": [{"shift": "白班", "start": "04:30", "end": "18:00"}]},
    {"shift_match": [{"shift": "白班", "start": "4点半", "end": "18:00"}, {"shift": "晚班", "start": "18:00", "end": "次日04:30"}]},
    # 开着匹配时上班班次（默认班次）必须是候选之一
    {"shift": "中班"},
    {"shift_match": [{"shift": "中班", "start": "04:30", "end": "18:00"}, {"shift": "晚班", "start": "18:00", "end": "次日04:30"}]},
])
async def test_match_problems_are_refused_without_a_backend_preview(mock_api, changes):
    _, preview = _setup(mock_api, GROUP)
    out = await _group({"changes": changes})
    assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured and not preview.called


async def test_overtime_rules_replace_the_whole_set_with_backend_enums(mock_api):
    _, preview = _setup(mock_api, GROUP)
    rules = [{"category": c, "compensation": "加班费", "multiplier": 1, "rounding_minutes": 30, "rounding_mode": "向下", "minimum_minutes": 30}
             for c in ("工作日", "休息日", "法定节假日")]
    out = await _group({"changes": {"overtime_enabled": True, "overtime_rules": rules}})
    sent = _sent(preview)
    assert sent["overtimeEnabled"] is True and [r["category"] for r in sent["overtimeRules"]] == [0, 1, 2]
    assert {(r["compensation"], r["roundingMinutes"], r["roundingMode"], r["minimumMinutes"], r["dailyCapMinutes"]) for r in sent["overtimeRules"]} == {(0, 30, 2, 30, None)}
    assert out.structured["previewToken"]


# 容忍分钟原样交给后端，没写就是空（不容忍），不补值
@pytest.mark.parametrize("given,sent_value", [({"rounding_tolerance_minutes": 5}, 5), ({}, None)])
async def test_overtime_rounding_tolerance_is_sent_as_given(mock_api, given, sent_value):
    _, preview = _setup(mock_api, GROUP)
    rules = [{"category": c, "compensation": "加班费", "multiplier": 1, "rounding_minutes": 60, "rounding_mode": "向下", **given}
             for c in ("工作日", "休息日", "法定节假日")]
    await _group({"changes": {"overtime_rules": rules}})
    assert {r["roundingToleranceMinutes"] for r in _sent(preview)["overtimeRules"]} == {sent_value}


@pytest.mark.parametrize("rules", [[{"category": "工作日", "compensation": "加班费", "rate": 1}], [{"category": "周末", "compensation": "加班费"}], "全部向下"])
async def test_overtime_rules_with_unknown_keys_or_values_are_refused(mock_api, rules):
    _, preview = _setup(mock_api, GROUP)
    out = await _group({"changes": {"overtime_rules": rules}})
    assert out.structured["outcome"] == "refused" and not preview.called


async def test_shift_overtime_start_next_day_and_version_fields(mock_api):
    _setup(mock_api)
    route = mock_api.post("/api/attendance/shifts/s1/update/preview").mock(return_value=httpx.Response(200, json=IMPACT))
    mock_api.get("/api/attendance/shifts/s1/version").mock(return_value=httpx.Response(200, json=SHIFT))
    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "shift_update", "params": {"shift": "白班", "effective_from": "2026-12-01",
                                                                                                    "changes": {"overtime_start_time": "次日01:00"}}})
    sent = _sent(route)
    assert sent["overtimeStartTime"] == "1.01:00:00" and sent["effectiveFrom"] == "2026-12-01" and "colorIndex" not in sent
    assert out.structured["impact"]["fieldChanges"][0]["to"] == "次日 01:00"


async def test_describe_shows_versions_and_shift_match_only_when_present(mock_api):
    from hrc_mcp.tools import describe_config
    _setup(mock_api)
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [VERSIONED, {**GROUP, "id": "g2", "code": "G2", "name": "常白班组", "shiftMatch": None}], "totalCount": 2}))
    mock_api.get("/api/attendance/holiday-calendars").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "groups"})
    versioned, single = out.text.split("  - ")[1:3]
    assert "今天在用2026-11-01 起的一版" in versioned and "共 2 版" in versioned and "白班 04:30–18:00、晚班 18:00–次日 04:30" in versioned
    assert "版" not in single.split("：")[0] and "按打卡匹配" not in single


NEW = {**GROUP, "makeupDeadlineHours": 72, "rulesEffectiveFrom": "2026-11-01", "versions": VERSIONED["versions"]}


def _two_versions(mock_api):
    version, preview = _setup(mock_api)
    version.mock(side_effect=lambda request: httpx.Response(200, json=OLD if request.url.params["date"] < "2026-11-01" else NEW))
    mock_api.get("/api/attendance/holiday-calendars").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    return preview


async def _delete_version(**params):
    return await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "attendance_group_version_delete", "params": {"group": "大小周考勤", **params}})


# 删掉的那一版管的日子改按相邻一版算：有上一版取上一版，删最早一版取下一版
@pytest.mark.parametrize("params, change, query", [
    ({"effective_from": "2026-11-01"}, "72 → 48", {"effectiveFrom": "2026-11-01"}),
    ({"undated_version": True}, "48 → 72", {"undatedVersion": "true"}),
])
async def test_deleting_a_version_shows_what_takes_over_and_deletes_only_it(mock_api, params, change, query):
    from hrc_mcp.tools import apply_change
    preview = _two_versions(mock_api)
    out = await _delete_version(**params)
    assert change in out.text and "自动重算" in out.text and "不能恢复" in out.text
    assert _sent(preview)["effectiveFrom"] == params.get("effective_from")
    apply_change.STORE = preview_change.STORE
    route = mock_api.delete("/api/attendance/attendance-groups/g1/version").mock(return_value=httpx.Response(200, json={"items": [{"periodCode": "2026-11"}]}))
    done = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": out.structured["previewToken"]})
    assert dict(route.calls.last.request.url.params) == query and "2026-11" in done.text and not done.is_error


@pytest.mark.parametrize("params", [{}, {"effective_from": "2026-12-01"}])
async def test_deleting_an_unclear_or_missing_version_is_refused(mock_api, params):
    _two_versions(mock_api)
    out = await _delete_version(**params)
    assert out.structured["outcome"] == "refused" and "2026-11-01 起" in out.text


async def test_the_only_version_cannot_be_deleted(mock_api):
    _setup(mock_api, GROUP)
    assert (await _delete_version(undated_version=True)).structured["outcome"] == "refused"


async def test_describing_one_group_says_what_each_version_changed(mock_api):
    from hrc_mcp.tools import describe_config
    _two_versions(mock_api)
    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "groups", "query": "大小周考勤"})
    assert "2026-11-01 起的一版，与上一版比：补卡截止（小时）：48 → 72" in out.text
