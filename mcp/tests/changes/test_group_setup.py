import json
from datetime import date

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.changes import config, creation, examples, pattern, resolve
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import preview_change

BASE = "http://host:8080"
FIXED = {"type": 0, "lateToleranceMinutes": 10, "earlyLeaveToleranceMinutes": 0, "versions": [], "rulesEffectiveFrom": None, "overtimeStartTime": None}
SHIFTS = [{"id": "s1", "code": "D", "name": "白班", **FIXED, "segments": [{"index": 0, "start": "08:00:00", "end": "17:00:00"}], "overtimeStartTime": "17:30:00"},
          {"id": "s2", "code": "N", "name": "晚班", **FIXED, "segments": [{"index": 0, "start": "20:00:00", "end": "1.08:00:00"}], "overtimeStartTime": "1.08:00:00"},
          {"id": "s3", "code": "F", "name": "自由", **FIXED, "type": 2, "segments": []}]
WEEKLY = {"type": 0, "shiftId": "s1", "restDays": [0], "altRestDays": [], "sequence": [], "anchorDate": None, "rotationWeeks": None}
OVERTIME = [{"category": c, "compensation": 0, "multiplier": 1, "roundingMinutes": 30, "roundingMode": 2, "dailyCapMinutes": None, "minimumMinutes": None, "roundingToleranceMinutes": 5} for c in (0, 1, 2)]
GROUP = {"id": "g1", "code": "G1", "name": "装配组", "workPattern": WEEKLY, "holidayCalendarCode": "CN", "monthlyOvertimeCapMinutes": None, "makeupDeadlineHours": 72,
         "generateIssues": True, "settlementMode": 0, "lateAbsenceGraceMinutes": 30, "lateAbsenceStepMinutes": 60, "earlyLeaveAbsenceGraceMinutes": None,
         "earlyLeaveAbsenceStepMinutes": None, "overtimeEnabled": True, "overtimeRules": OVERTIME,
         "shiftMatch": {"candidates": [{"shiftId": "s1", "windowStart": "04:30:00", "windowEnd": "18:00:00"}, {"shiftId": "s2", "windowStart": "18:00:00", "windowEnd": "1.04:30:00"}]},
         "rulesEffectiveFrom": None, "versions": [{"effectiveFrom": None, "name": "装配组"}]}


@pytest.fixture
def api(mock_api):
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"items": SHIFTS, "totalCount": 3}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [GROUP], "totalCount": 1}))
    mock_api.get("/api/attendance/attendance-groups/g1").mock(return_value=httpx.Response(200, json=GROUP))
    mock_api.get("/api/attendance/attendance-groups/g1/version").mock(return_value=httpx.Response(200, json=GROUP))
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": []}))
    mock_api.preview = mock_api.post("/api/attendance/attendance-groups/g1/update/preview").mock(
        return_value=httpx.Response(200, json={"changedFields": ["X"], "days": 0, "employees": 0, "from": None, "to": None}))
    return mock_api


async def _create(**p):
    return await creation.preview_group_create(HrcApi(BASE), "tok", {"code": "NEW", "name": "新组", **p}, [])


async def _update(**changes):
    preview_change.STORE = PreviewStore()
    return await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "attendance_group_update", "params": {"group": "装配组", "effective_from": "2099-12-07", "changes": changes}})


async def test_group_like_another_copies_everything_not_given(api):
    body = (await _create(like="装配组", makeup_deadline_hours=24)).payload["body"]
    assert (body["code"], body["name"], body["makeupDeadlineHours"]) == ("NEW", "新组", 24)
    copied = set(config.GROUP_FIELDS) - {"code", "name", "makeupDeadlineHours"}
    assert {k: body[k] for k in copied} == {k: GROUP[k] for k in copied}


async def test_group_like_another_names_only_the_differences(api):
    text = (await _create(like="装配组", makeup_deadline_hours=24)).text_summary
    differ = text.split("与它不同的：")[1].split("\n")[0]
    assert "24 小时" in differ and "休息日" not in differ and "迟到" not in differ


async def test_new_group_without_like_has_no_rule_that_was_not_given(api):
    body = (await _create(pattern="周固定", shift="白班", rest_days=["日"])).payload["body"]
    assert body["shiftMatch"] is None and body["overtimeRules"] == [] and body["overtimeEnabled"] is False
    assert all(body[k] is None for k in ("makeupDeadlineHours", "lateAbsenceGraceMinutes", "earlyLeaveAbsenceGraceMinutes"))


async def test_new_group_carries_match_and_overtime(api):
    rules = [{"category": c, "compensation": "加班费", "multiplier": 1} for c in ("工作日", "休息日", "法定节假日")]
    body = (await _create(pattern="周固定", shift="白班", rest_days=[], overtime_enabled=True, overtime_rules=rules,
                          shift_match=[{"shift": "白班", "start": "04:30", "end": "18:00"}, {"shift": "晚班", "start": "18:00", "end": "次日04:30"}])).payload["body"]
    assert len(body["overtimeRules"]) == 3 and body["overtimeEnabled"] is True and body["workPattern"]["restDays"] == []
    assert body["shiftMatch"]["candidates"][1] == {"shiftId": "s2", "windowStart": "18:00:00", "windowEnd": "1.04:30:00"}


@pytest.mark.parametrize("p", [
    {"overtime_rules": [{"category": "工作日", "compensation": "加班费", "multiplier": 1}]},   # 三类没配齐
    {"shift_match": [{"shift": "晚班", "start": "18:00", "end": "次日04:30"}, {"shift": "自由", "start": "04:30", "end": "18:00"}]},   # 上班班次不在候选里
])
async def test_new_group_problems_are_refused_before_hr_agrees(api, p):
    out = await _create(pattern="周固定", shift="白班", rest_days=["日"], **p)
    assert out.blocked and not out.payload


async def test_switching_pattern_keeps_shared_items_and_clears_unused(api):
    out = await _update(pattern="轮换", sequence=["白班", "晚班"], rotation_weeks=2, anchor_date="2099-12-07", shift_match=None)
    sent = json.loads(api.preview.calls.last.request.content)["workPattern"]
    assert sent == {"type": 3, "shiftId": None, "restDays": [0], "altRestDays": [], "sequence": ["s1", "s2"], "anchorDate": "2099-12-07", "rotationWeeks": 2}
    changed = {c["field"] for c in out.structured["impact"]["fieldChanges"]}
    assert {"pattern", "sequence", "rotation_weeks", "anchor_date"} <= changed and "rest_days" not in changed
    assert "基准日会全部清空" in out.text
    assert "基准日会全部清空" not in (await _update(rest_days=["六"])).text


@pytest.mark.parametrize("changes", [
    {"pattern": "大小周"},                                                                             # 缺另一种周与基准日
    {"pattern": "大小周", "alt_rest_days": ["六", "日"], "anchor_date": "2099-12-08"},                 # 不是周一
    {"pattern": "轮换", "sequence": ["白班", "休"], "rotation_weeks": 1, "anchor_date": "2099-12-07"},  # 轮换顺序里不写休
    {"sequence": ["白班", "晚班"]},                                                                    # 周固定用不到序列
    {"pattern": "三班倒"},
])
async def test_pattern_problems_are_refused(api, changes):
    out = await _update(**changes)
    assert "previewToken" not in out.structured and not api.preview.called


# 2026-12-07 是周一；与后端 WorkPattern.ShiftIdOn 逐项对齐，含基准日之前的倒推
@pytest.mark.parametrize("p, expected", [
    ({"type": 0, "shiftId": "s1", "restDays": [0]}, {"2026-12-12": "s1", "2026-12-13": None}),
    ({"type": 1, "shiftId": "s1", "restDays": [0], "altRestDays": [0, 6], "anchorDate": "2026-12-07"},
     {"2026-12-12": "s1", "2026-12-19": None, "2026-12-05": None, "2026-11-28": "s1"}),
    ({"type": 2, "sequence": ["s1", "s2", None], "anchorDate": "2026-12-07"}, {"2026-12-08": "s2", "2026-12-09": None, "2026-12-06": None, "2026-12-05": "s2"}),
    ({"type": 3, "sequence": ["s1", "s2"], "restDays": [0], "rotationWeeks": 2, "anchorDate": "2026-12-07"},
     {"2026-12-14": "s1", "2026-12-21": "s2", "2026-12-20": None, "2026-12-02": "s2", "2026-11-23": "s2", "2026-11-16": "s1"}),
    ({"type": "AlternatingWeekly", "shiftId": "s1", "restDays": ["Sunday"], "altRestDays": ["Saturday", "Sunday"], "anchorDate": "2026-12-07"}, {"2026-12-19": None, "2026-12-12": "s1"}),
])
def test_schedule_expansion(p, expected):
    assert {d: pattern.shift_on(p, date.fromisoformat(d)) for d in expected} == expected


def test_calendar_shows_a_whole_rotation_and_says_when_it_is_cut():
    names = {"s1": "白班", "s2": "晚班"}
    p = {"type": 3, "sequence": ["s1", "s2"], "restDays": [0], "rotationWeeks": 3, "anchorDate": "2026-12-07"}
    assert "晚班" in pattern.calendar(p, date(2026, 12, 7), names) and "没列到" not in pattern.calendar(p, date(2026, 12, 7), names)
    assert "没列到" in pattern.calendar({**p, "rotationWeeks": 12}, date(2026, 12, 7), names)


@pytest.mark.parametrize("group, shown", [
    ({"lateAbsenceGraceMinutes": 30, "lateAbsenceStepMinutes": 60},
     ["08:10 到 → 正常", "08:11 到 → 迟到 11 分钟", "08:30 到 → 迟到 30 分钟", "08:31 到 → 旷工 60 分钟"]),
    ({"lateAbsenceGraceMinutes": None, "lateAbsenceStepMinutes": None}, ["08:10 到 → 正常", "08:11 到 → 迟到 11 分钟"]),
    # 宽限不大于容忍：没有「迟到」这一档
    ({"lateAbsenceGraceMinutes": 5, "lateAbsenceStepMinutes": 30}, ["08:10 到 → 正常", "08:11 到 → 旷工 30 分钟"]),
])
def test_judgement_examples_follow_the_configured_boundaries(group, shown):
    text = examples.render({"settlementMode": 0, "generateIssues": True, **group}, SHIFTS[:1])
    assert all(line in text for line in shown) and text.count("到 →") == len(shown)
    assert "16:59 走 → 早退 1 分钟" in text


def test_judgement_examples_stop_at_the_first_break():
    shift = {**SHIFTS[0], "restBreaks": [{"start": "10:00:00", "end": "10:10:00"}, {"start": "15:30:00", "end": "15:40:00"}]}
    ladder = {"settlementMode": 0, "lateAbsenceGraceMinutes": 120, "lateAbsenceStepMinutes": 600}
    text = examples.render(ladder, [shift])
    assert "10:00 到 → 迟到 120 分钟" in text and "10:01 到" not in text
    early = examples.render({**ladder, "lateAbsenceGraceMinutes": 60}, [shift])
    assert "09:01 到 → 旷工 520 分钟" in early


def test_overnight_examples_use_next_day_clock():
    assert "次日 07:59 走 → 早退 1 分钟" in examples.render({"settlementMode": 0}, SHIFTS[1:2])


@pytest.mark.parametrize("group, shifts", [({"settlementMode": 1}, SHIFTS[:1]), ({"settlementMode": 2}, SHIFTS[:1]), ({"generateIssues": False}, SHIFTS[:1]), ({}, SHIFTS[2:])])
def test_no_examples_when_nothing_is_judged(group, shifts):
    text = examples.render(group, shifts)
    assert "→" not in text and "不举" in text


async def test_examples_use_the_shift_version_of_the_start_day(mock_api):
    mock_api.get("/api/attendance/shifts/s1/version").mock(return_value=httpx.Response(200, json={**SHIFTS[0], "lateToleranceMinutes": 3}))
    listed = [{**SHIFTS[0], "rulesEffectiveFrom": "2026-10-01", "versions": [{"effectiveFrom": "2026-10-01"}, {"effectiveFrom": "2026-12-01"}]}]
    at = lambda d: examples.shifts_at(HrcApi(BASE), "tok", ["s1"], listed, d)
    assert [(await at(date(2026, 11, 30)))[0]["lateToleranceMinutes"], (await at(date(2026, 12, 1)))[0]["lateToleranceMinutes"]] == [10, 3]


async def test_shift_create_accepts_next_day_clocks(api):
    out = await creation.preview_shift_create(HrcApi(BASE), "tok", {
        "code": "N2", "name": "夜班", "type": "固定班", "late_tolerance_minutes": 0, "early_leave_tolerance_minutes": 0, "overtime_start_time": "次日08:30",
        "lunch_start": "次日00:00", "lunch_end": "次日01:00",
        "segments": [{"start": "20:00", "end": "次日08:00"}], "punch_window_start": "18:00", "punch_window_end": "次日14:00"}, [])
    body = out.payload["body"]
    assert (body["segments"][0]["end"], body["punchWindowEnd"], body["overtimeStartTime"]) == ("1.08:00:00", "1.14:00:00", "1.08:30:00")
    with pytest.raises(resolve.ResolveError):
        await creation.preview_shift_create(HrcApi(BASE), "tok", {"code": "N2", "name": "夜班", "type": "固定班", "late_tolerance_minutes": 0, "early_leave_tolerance_minutes": 0,
                                                                  "segments": [{"start": "晚上八点", "end": "次日08:00"}]}, [])


def test_describe_shows_cycle_and_rotation():
    from hrc_mcp.tools.describe import groups
    names = {"s1": "白班", "s2": "晚班"}
    wp = {"type": 3, "sequence": ["s1", "s2"], "restDays": [0], "rotationWeeks": 2, "anchorDate": "2026-12-07"}
    assert "白班、晚班" in groups._rest_text(groups._row({"id": "g", "workPattern": wp}, names, {})) and "每 2 周" in groups._rest_text(groups._row({"id": "g", "workPattern": wp}, names, {}))
    assert "白班、休" in groups._rest_text(groups._row({"id": "g", "workPattern": {"type": 2, "sequence": ["s1", None], "anchorDate": "2026-12-07"}}, names, {}))


def test_overtime_examples_sit_on_the_rule_boundaries():
    from hrc_mcp.changes import overtime
    rule = {"category": 0, "roundingMinutes": 30, "roundingMode": 2, "minimumMinutes": 30, "roundingToleranceMinutes": 5, "dailyCapMinutes": 180}
    text = overtime.render({"overtimeEnabled": True, "settlementMode": 0, "overtimeRules": [rule, {**rule, "category": 1}, {**rule, "category": 2, "roundingMinutes": 60}]}, [SHIFTS[0]])
    assert "17:59 下班 → 加班 0 分钟" in text and "18:00 下班 → 加班 30 分钟" in text
    assert "18:24 下班 → 加班 30 分钟" in text and "18:25 下班 → 加班 60 分钟" in text
    assert "21:00 下班 → 加班 180 分钟" in text and "休息日：在岗时间都算加班，取整规则与工作日相同" in text


# 与后端 OvertimeCalculator.Round 逐项对齐
@pytest.mark.parametrize("minutes, rule, expected", [
    (44, {"roundingMinutes": 30, "roundingMode": 1}, 30), (45, {"roundingMinutes": 30, "roundingMode": 1}, 60),
    (31, {"roundingMinutes": 30, "roundingMode": 0}, 60), (55, {"roundingMinutes": 60, "roundingMode": 2, "roundingToleranceMinutes": 5}, 60),
    (29, {"minimumMinutes": 30}, 0), (77, {"roundingMinutes": 0}, 77), (500, {"dailyCapMinutes": 180}, 180)])
def test_overtime_rounding_matches_the_backend(minutes, rule, expected):
    from hrc_mcp.changes import overtime
    from hrc_mcp.labels import label
    if rule.get("roundingMode") is not None:
        rule = {**rule, "roundingMode": {v: k for k, v in {m: label("rounding_mode", m) for m in (0, 1, 2)}.items()}[{0: "向上", 1: "四舍五入", 2: "向下"}[rule["roundingMode"]]]}
    assert overtime.round_minutes(minutes, rule) == expected


async def test_changing_one_overtime_item_keeps_the_others(api):
    out = await _update(overtime_changes=[{"category": "工作日", "minimum_minutes": 60}, {"category": "全部", "rounding_tolerance_minutes": None}])
    change = next(c for c in out.structured["impact"]["fieldChanges"] if c["field"] == "overtime_rules")
    assert change["from"] == "工作日 起步 未设、取整容忍 5 分钟；休息日、法定节假日 取整容忍 5 分钟"
    assert change["to"] == "工作日 起步 60 分钟、取整容忍 未设；休息日、法定节假日 取整容忍 未设"
    sent = json.loads(api.preview.calls.last.request.content)["overtimeRules"]
    assert [(r["category"], r["minimumMinutes"], r["roundingToleranceMinutes"], r["roundingMinutes"]) for r in sent] == [(0, 60, None, 30), (1, None, None, 30), (2, None, None, 30)]


async def test_overtime_needs_a_start_time_on_every_shift_used(api):
    api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json={"items": [{**SHIFTS[0], "overtimeStartTime": None}, *SHIFTS[1:]], "totalCount": 3}))
    out = await _update(overtime_changes=[{"category": "全部", "minimum_minutes": 60}])
    assert "白班" in out.text and not api.preview.called


SHIFT_IMPACT = {"changedFields": ["X"], "days": 0, "employees": 0, "from": None, "to": None}


async def _shift_update(api, **changes):
    api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json={"standardWorkdayMinutes": 540}))
    api.get("/api/attendance/shifts/s1").mock(return_value=httpx.Response(200, json=SHIFTS[0]))
    api.get("/api/attendance/shifts/s1/version").mock(return_value=httpx.Response(200, json=SHIFTS[0]))
    api.shift_preview = api.post("/api/attendance/shifts/s1/update/preview").mock(return_value=httpx.Response(200, json=SHIFT_IMPACT))
    preview_change.STORE = PreviewStore()
    return await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "shift_update", "params": {"shift": "白班", "effective_from": "2099-12-07", "changes": changes}})


async def test_shift_change_shows_the_effect_in_the_groups_using_it(api):
    out = await _shift_update(api, overtime_start_time="18:00")
    assert "装配组" in out.text and "18:00 起算" in out.text and "18:25 下班 → 加班 30 分钟" in out.text


@pytest.mark.parametrize("changes", [{"overtime_start_time": "07:00"}, {"punch_window_start": "09:00", "punch_window_end": "20:00"},
                                     {"punch_window_start": "06:00"}, {"lunch_start": "12:00"}, {"segments": [{"start": "18:00", "end": "08:00"}]},
                                     {"overtime_start_time": None}])
async def test_shift_change_the_backend_would_reject_is_refused_first(api, changes):
    out = await _shift_update(api, **changes)
    assert "previewToken" not in out.structured and not api.shift_preview.called


async def test_shift_like_another_copies_everything_not_given(api):
    api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json={"standardWorkdayMinutes": 540}))
    api.get("/api/attendance/shifts/s1").mock(return_value=httpx.Response(200, json=SHIFTS[0]))
    body = (await creation.preview_shift_create(HrcApi(BASE), "tok", {"code": "D2", "name": "白班二", "like": "白班", "overtime_start_time": "18:00"}, [])).payload["body"]
    assert (body["lateToleranceMinutes"], body["segments"], body["overtimeStartTime"]) == (10, SHIFTS[0]["segments"], "18:00:00")
