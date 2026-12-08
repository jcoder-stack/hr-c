import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.changes import creation, resolve
from hrc_mcp.periods import parse_periods

BASE = "http://host:8080"
PERIODS = parse_periods([{"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0}])
SHIFTS = {"items": [{"id": "s1", "name": "白班", "code": "S1"}], "totalCount": 1}


async def test_shift_without_required_business_parameters_raises(mock_api):
    # 净工时、迟到容差没有默认值：不给就问，不替 HR 选
    with pytest.raises(resolve.ResolveError, match="净工时"):
        await creation.preview_shift_create(HrcApi(BASE), "tok", {
            "code": "S2", "name": "弹性班", "type": "弹性班",
            "late_tolerance_minutes": 10, "early_leave_tolerance_minutes": 10,
            "flex_in_start": "08:00", "flex_in_end": "09:00",
        }, PERIODS)
    with pytest.raises(resolve.ResolveError, match="零容忍"):
        await creation.preview_shift_create(HrcApi(BASE), "tok", {
            "code": "S1", "name": "固定班", "type": "固定班",
            "early_leave_tolerance_minutes": 5,
            "segments": [{"start": "08:00", "end": "12:00"}],
        }, PERIODS)


async def test_complete_fixed_shift_body_and_text(mock_api):
    out = await creation.preview_shift_create(HrcApi(BASE), "tok", {
        "code": "S1", "name": "固定班", "type": "固定班",
        "late_tolerance_minutes": 5, "early_leave_tolerance_minutes": 10,
        "segments": [{"start": "08:00", "end": "12:00"}, {"start": "13:30", "end": "17:30"}],
    }, PERIODS)

    body = out.payload["body"]
    assert body["type"] == 0
    assert body["segments"] == [
        {"index": 0, "start": "08:00:00", "end": "12:00:00"},
        {"index": 1, "start": "13:30:00", "end": "17:30:00"},
    ]
    assert body["lateToleranceMinutes"] == 5
    assert body["recalculateAfterSave"] is False
    assert "午休 未设" in out.text_summary


async def test_complete_alternating_weekly_group_body_and_text(mock_api):
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFTS))

    out = await creation.preview_group_create(HrcApi(BASE), "tok", {
        "code": "G1", "name": "大小周组", "pattern": "大小周", "shift": "白班",
        "rest_days": ["日", "六"], "alt_rest_days": ["日"], "anchor_date": "2026-01-05",
    }, PERIODS)

    body = out.payload["body"]
    assert body["workPattern"]["type"] == 1
    assert body["workPattern"]["restDays"] == [0, 6]
    assert body["workPattern"]["altRestDays"] == [0]
    assert body["workPattern"]["anchorDate"] == "2026-01-05"
    assert body["workPattern"]["shiftId"] == "s1"
    assert "generateIssues" not in body
    assert "settlementMode" not in body
    assert "未设（不限制）" in out.text_summary
    assert "未设（不折算）" in out.text_summary


async def test_weekly_group_without_rest_days_raises(mock_api):
    mock_api.get("/api/attendance/shifts").mock(return_value=httpx.Response(200, json=SHIFTS))
    with pytest.raises(resolve.ResolveError):
        await creation.preview_group_create(HrcApi(BASE), "tok", {
            "code": "G2", "name": "周固定组", "pattern": "周固定", "shift": "白班",
        }, PERIODS)


async def test_unknown_enum_value_lists_choices_but_missing_param_stays_a_key_error(mock_api):
    with pytest.raises(resolve.ResolveError, match="周固定"):
        await creation.preview_group_create(HrcApi(BASE), "tok", {"code": "G", "name": "组", "pattern": "随便"}, PERIODS)
    with pytest.raises(resolve.ResolveError, match="系统核算 / 全勤推定 / 人工核算"):
        creation.parse_label("settlement_mode", "乱写")
    with pytest.raises(KeyError):
        await creation.preview_group_create(HrcApi(BASE), "tok", {"name": "组", "pattern": "循环", "anchor_date": "2026-09-01", "sequence": ["休"]}, PERIODS)


def _shift(**changes):
    return {"code": "N", "name": "夜班", "type": "固定班", "late_tolerance_minutes": 0, "early_leave_tolerance_minutes": 0,
            "segments": [{"start": "20:00", "end": "次日05:00"}], **changes}


@pytest.mark.parametrize("changes, word", [
    ({}, "没有休息时段"),
    ({"lunch_start": "次日00:00"}, "一起给"),
    ({"lunch_start": "00:00", "lunch_end": "01:00"}, "上下班时间之内"),
    ({"type": "弹性班", "segments": [], "flex_in_start": "08:00", "flex_in_end": "09:00", "work_duration_minutes": 480}, "2 或 4"),
])
async def test_shift_the_backend_would_reject_is_refused_before_hr_agrees(mock_api, changes, word):
    mock_api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json={"standardWorkdayMinutes": 480}))
    with pytest.raises(resolve.ResolveError, match=word):
        await creation.preview_shift_create(HrcApi(BASE), "tok", _shift(**changes), PERIODS)


async def test_overnight_shift_with_rest_passes(mock_api):
    out = await creation.preview_shift_create(HrcApi(BASE), "tok", _shift(lunch_start="次日00:00", lunch_end="次日01:00"), PERIODS)
    assert out.payload["body"]["lunchStart"] == "1.00:00:00"


DAY = {"code": "D", "name": "白班", "segments": [{"start": "08:00", "end": "11:40"}, {"start": "13:00", "end": "17:40"}]}


@pytest.mark.parametrize("breaks, word", [
    ([{"start": "11:30", "end": "13:10"}], "打卡段里面"),
    ([{"start": "08:00", "end": "08:10"}], "打卡段里面"),
    ([{"start": "10:10", "end": "10:00"}], "晚于开始"),
    ([{"start": "10:00", "end": "10:10"}, {"start": "10:05", "end": "10:15"}], "不能重叠"),
    (["10:00"], "班内休息要写成"),
])
async def test_breaks_the_backend_would_reject_are_refused(mock_api, breaks, word):
    with pytest.raises(resolve.ResolveError, match=word):
        await creation.preview_shift_create(HrcApi(BASE), "tok", _shift(**DAY, rest_breaks=breaks), PERIODS)


async def test_breaks_reach_the_body_and_the_preview(mock_api):
    out = await creation.preview_shift_create(HrcApi(BASE), "tok", _shift(**DAY, rest_breaks=[{"start": "15:30", "end": "15:40"}, {"start": "10:00", "end": "10:10"}]), PERIODS)
    assert out.payload["body"]["restBreaks"] == [{"start": "10:00:00", "end": "10:10:00"}, {"start": "15:30:00", "end": "15:40:00"}]
    assert "10:00~10:10" in out.text_summary


async def test_only_fixed_shifts_take_breaks(mock_api):
    with pytest.raises(resolve.ResolveError, match="只有固定班"):
        await creation.preview_shift_create(HrcApi(BASE), "tok", _shift(type="自由打卡", segments=[], rest_breaks=[{"start": "10:00", "end": "10:10"}]), PERIODS)
