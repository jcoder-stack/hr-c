import json

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.changes import REGISTRY
from hrc_mcp.changes import corrections  # noqa: F401  导入即注册四个 change_kind
from hrc_mcp.changes.resolve import ResolveError

from ..tools.fixtures import BASE, mock_employee, mock_period_for_date

@pytest.fixture(autouse=True)
def _natural_periods(mock_api):
    mock_period_for_date(mock_api)


FIXTURE_PREVIEW = {
    "days": [
        {"date": "2026-08-04", "before": {"issueFlags": 16, "absentMinutes": 90, "lateMinutes": 0, "earlyLeaveMinutes": 0},
         "after": {"issueFlags": 0, "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0}, "changed": True},
        {"date": "2026-08-05", "before": {"issueFlags": 0, "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0},
         "after": {"issueFlags": 0, "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0}, "changed": False},
    ],
    "suggestedDuration": 1,
    "suggestedUnit": 1,
    "totalAppliedMinutes": 480,
}

FIXTURE_NO_CHANGE = {
    "days": [
        {"date": "2026-08-05", "before": {"issueFlags": 0, "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0},
         "after": {"issueFlags": 0, "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0}, "changed": False},
    ],
    "suggestedDuration": 0,
    "suggestedUnit": 1,
    "totalAppliedMinutes": 0,
}

FIXTURE_LEAVE_MINUTES = {
    "days": [
        {"date": "2026-08-04", "before": {"issueFlags": 0, "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0, "leaveMinutes": 0},
         "after": {"issueFlags": 0, "absentMinutes": 0, "lateMinutes": 0, "earlyLeaveMinutes": 0, "leaveMinutes": 210}, "changed": True},
    ],
    "suggestedDuration": 1,
    "suggestedUnit": 0,
    "totalAppliedMinutes": 210,
}

FIXTURE_PUNCH_COUNT_ONLY = {
    "days": [
        {"date": "2026-08-04", "before": {"issueFlags": 0, "totalWorkMinutes": 480, "punchCount": 4},
         "after": {"issueFlags": 0, "totalWorkMinutes": 480, "punchCount": 5}, "changed": True},
    ],
    "suggestedDuration": 0,
    "suggestedUnit": 1,
    "totalAppliedMinutes": 0,
}

ACTIVE_EXCUSE = {"id": "corr-1", "kind": 3, "status": 0, "dateFrom": "2026-08-04", "dateTo": "2026-08-04",
                  "detail": "豁免当天判定", "creationTime": "2026-08-05T01:23:00Z", "reason": "系统故障"}
ACTIVE_CONFIRM = {**ACTIVE_EXCUSE, "id": "corr-9", "kind": 4, "detail": "确认无误：缺下班卡"}
REVIEW_ONLY_PREVIEW = {**FIXTURE_NO_CHANGE, "reviewOnly": True}

PUNCHES_2_08_04 = {"items": [
    {"id": "pk-1", "punchTimeUtc": "2026-08-04T01:00:00Z", "source": 0, "kind": 0},
    {"id": "pk-2", "punchTimeUtc": "2026-08-04T10:30:00Z", "source": 0, "kind": 0},
]}

CONFIRM_PREVIEW = {
    "confirmable": [
        {"date": "2026-08-04", "issueFlags": 8, "lateMinutes": 0, "earlyLeaveMinutes": 0, "absentMinutes": 0, "verdict": "缺下班卡"},
        {"date": "2026-08-06", "issueFlags": 1, "lateMinutes": 12, "earlyLeaveMinutes": 0, "absentMinutes": 0, "verdict": "迟到 12 分钟"},
    ],
    "skipped": [{"date": "2026-08-05", "reason": 1}, {"date": "2026-08-07", "reason": 0}],
}
CONFIRM_REASON = "已核对，确实是忘记打下班卡"
REVOKE_PREVIEW = {
    "revocable": [{"date": "2026-08-04", "correctionId": "c1", "verdict": "缺下班卡"}, {"date": "2026-08-06", "correctionId": "c2", "verdict": "迟到 12 分钟"}],
    "skipped": [{"date": "2026-08-05", "reason": 0}, {"date": "2026-09-01", "reason": 1}],
}
REVOKE_REASON = "整月确认错了，先撤回再逐天看"


def api():
    return HrcApi(BASE)


async def test_excuse_day_previews_before_after_and_reports_changed_days(mock_api):
    mock_employee(mock_api)
    route = mock_api.post("/api/attendance/corrections/preview").mock(return_value=httpx.Response(200, json=FIXTURE_PREVIEW))

    result = await REGISTRY["correction_excuse_day"].preview(
        api(), "tok", {"employee": "张三", "date": "2026-08-04", "excused_flags": ["旷工"], "reason": "系统故障导致漏打卡"}, [])

    assert "→ 正常" in result.text_summary and result.block_reason == ""
    body = json.loads(route.calls.last.request.content)
    assert body["excusedFlags"] == 16 and body["kind"] == 3 and body["reason"] == "系统故障导致漏打卡"
    fields = result.payload["fields"]
    assert fields["EmployeeId"] == "e1" and fields["Kind"] == 3 and fields["DateFrom"] == "2026-08-04" and fields["DateTo"] == "2026-08-04"
    assert fields["Reason"] == "系统故障导致漏打卡" and fields["ExcusedFlags"] == 16


async def test_inputs_that_cannot_resolve_stop_before_the_backend(mock_api):
    mock_employee(mock_api)
    previews = [mock_api.post(p) for p in ("/api/attendance/corrections/preview", "/api/attendance/corrections/confirm/preview",
                                           "/api/attendance/corrections/confirm/revoke/preview")]
    cases = [
        ("correction_excuse_day", {"employee": "张三", "date": "2026-08-04", "excused_flags": ["摸鱼"], "reason": "系统故障导致漏打卡"}, "摸鱼"),
        ("correction_add_request", {"employee": "张三", "request_kind": "出差", "date_from": "2026-08-04",
                                    "start": "09:00", "end": "18:00", "reason": "出差去上海拜访客户"}, "半天"),
        ("correction_excuse_day", {"employee": "张三", "date": "2026-08-04", "excused_flags": ["旷工"], "reason": "太短"}, "至少 5 个字"),
        ("correction_confirm", {"employee": "张三", "reason": CONFIRM_REASON}, "period"),
        # 空 dates 不等于整个周期
        ("correction_confirm_revoke", {"employee": "张三", "period": "2026-08", "dates": [], "reason": REVOKE_REASON}, "dates"),
    ]
    for kind, params, match in cases:
        with pytest.raises(ResolveError, match=match):
            await REGISTRY[kind].preview(api(), "tok", params, [])
    assert all(r.call_count == 0 for r in previews)


async def test_add_request_computes_or_keeps_the_stated_duration(mock_api):
    mock_employee(mock_api)
    route = mock_api.post("/api/attendance/corrections/preview").mock(return_value=httpx.Response(200, json=FIXTURE_PREVIEW))
    params = {"employee": "张三", "request_kind": "请假", "leave_type": "病假", "date_from": "2026-08-04",
              "start": "09:00", "end": "18:00", "reason": "感冒发烧在家休息"}

    computed = await REGISTRY["correction_add_request"].preview(api(), "tok", params, [])
    body = json.loads(route.calls.last.request.content)
    assert body["granularity"] == 0 and body["startLocal"] == "2026-08-04T09:00:00" and body["leaveType"] == 0
    assert computed.payload["fields"]["StatedDuration"] == 1 and computed.payload["fields"]["StatedUnit"] == 1

    given = await REGISTRY["correction_add_request"].preview(api(), "tok", {**params, "stated_duration": 4, "stated_unit": "小时"}, [])
    assert given.payload["fields"]["StatedDuration"] == 4 and given.payload["fields"]["StatedUnit"] == 0


async def test_add_request_preview_shows_leave_minutes_even_when_flags_are_unchanged(mock_api):
    # 补请假单常常不碰任何判罚旗标，只多了请假分钟数；改前改后不能都渲染成「正常」看着像没变
    mock_employee(mock_api)
    mock_api.post("/api/attendance/corrections/preview").mock(return_value=httpx.Response(200, json=FIXTURE_LEAVE_MINUTES))

    result = await REGISTRY["correction_add_request"].preview(api(), "tok", {
        "employee": "张三", "request_kind": "请假", "leave_type": "病假", "date_from": "2026-08-04",
        "start": "09:00", "end": "12:30", "reason": "上午请假去医院复查"}, [])

    assert "3 小时 30 分" in result.text_summary


async def test_void_punch_matches_the_card_at_that_local_time_or_lists_the_real_ones(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/punches").mock(return_value=httpx.Response(200, json=PUNCHES_2_08_04))
    mock_api.post("/api/attendance/corrections/preview").mock(return_value=httpx.Response(200, json=FIXTURE_PREVIEW))
    kind = REGISTRY["correction_void_punch"]

    result = await kind.preview(api(), "tok", {"employee": "张三", "date": "2026-08-04", "time": "18:30", "reason": "重复打卡需要作废"}, [])
    assert result.payload["fields"]["PunchId"] == "pk-2"

    with pytest.raises(ResolveError) as err:
        await kind.preview(api(), "tok", {"employee": "张三", "date": "2026-08-04", "time": "12:00", "reason": "重复打卡需要作废"}, [])
    assert "09:00" in str(err.value) and "18:30" in str(err.value)


async def test_add_punch_preview_shows_punch_count_when_thats_the_only_change(mock_api):
    # 补卡不影响工时判定时只看 issueFlags/工时会渲染成「正常 → 正常」；changed=True 说明多了一张卡，得把 punchCount 摆出来
    mock_employee(mock_api)
    mock_api.post("/api/attendance/corrections/preview").mock(return_value=httpx.Response(200, json=FIXTURE_PUNCH_COUNT_ONLY))

    result = await REGISTRY["correction_add_punch"].preview(api(), "tok", {"employee": "张三", "date": "2026-08-04", "time": "12:00", "reason": "漏打了午休外出卡"}, [])

    assert "4 次" in result.text_summary and "5 次" in result.text_summary


async def test_previews_that_change_nothing_are_refused(mock_api):
    mock_employee(mock_api)
    mock_api.post("/api/attendance/corrections/preview").mock(return_value=httpx.Response(200, json=FIXTURE_NO_CHANGE))
    mock_api.post("/api/attendance/corrections/confirm/preview").mock(
        return_value=httpx.Response(200, json={"confirmable": [], "skipped": [{"date": "2026-08-05", "reason": 2}]}))
    mock_api.post("/api/attendance/corrections/confirm/revoke/preview").mock(
        return_value=httpx.Response(200, json={"revocable": [], "skipped": [{"date": "2026-08-05", "reason": 0}]}))

    for kind, params in [
        ("correction_excuse_day", {"employee": "张三", "date": "2026-08-05", "excused_flags": ["旷工"], "reason": "系统故障导致漏打卡"}),
        ("correction_confirm", {"employee": "张三", "period": "2026-08", "reason": CONFIRM_REASON}),
        ("correction_confirm_revoke", {"employee": "张三", "period": "2026-08", "reason": REVOKE_REASON}),
    ]:
        result = await REGISTRY[kind].preview(api(), "tok", params, [])
        assert result.block_reason == "refused", kind


async def test_revoke_finds_the_unique_active_correction_and_previews_the_after_state(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/corrections/by-employee/e1").mock(return_value=httpx.Response(200, json={"items": [ACTIVE_EXCUSE]}))
    route = mock_api.post("/api/attendance/corrections/corr-1/revoke/preview").mock(return_value=httpx.Response(200, json=FIXTURE_PREVIEW))

    result = await REGISTRY["correction_revoke"].preview(api(), "tok", {"employee": "张三", "date": "2026-08-04", "reason": "误操作，需要撤销这条豁免"}, [])

    assert route.called and result.block_reason == ""
    assert "豁免当天判定" in result.text_summary and "→ 正常" in result.text_summary
    assert result.payload == {"correctionId": "corr-1", "reason": "误操作，需要撤销这条豁免"}


async def test_revoke_confirm_is_review_only_not_refused(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/corrections/by-employee/e1").mock(return_value=httpx.Response(200, json={"items": [ACTIVE_CONFIRM]}))
    mock_api.post("/api/attendance/corrections/corr-9/revoke/preview").mock(return_value=httpx.Response(200, json=REVIEW_ONLY_PREVIEW))

    result = await REGISTRY["correction_revoke"].preview(
        api(), "tok", {"employee": "张三", "date": "2026-08-04", "kind": "确认无误", "reason": "确认错了，撤销这次确认"}, [])

    assert result.block_reason == "" and "未复核" in result.text_summary
    assert result.payload == {"correctionId": "corr-9", "reason": "确认错了，撤销这次确认"}


async def test_revoke_kind_filter_narrows_down_to_one_candidate(mock_api):
    mock_employee(mock_api)
    other = {**ACTIVE_EXCUSE, "id": "corr-2", "kind": 0, "detail": "补打卡 09:00"}
    mock_api.get("/api/attendance/corrections/by-employee/e1").mock(return_value=httpx.Response(200, json={"items": [ACTIVE_EXCUSE, other]}))
    route = mock_api.post("/api/attendance/corrections/corr-2/revoke/preview").mock(return_value=httpx.Response(200, json=FIXTURE_PREVIEW))

    result = await REGISTRY["correction_revoke"].preview(api(), "tok", {"employee": "张三", "date": "2026-08-04", "kind": "补打卡", "reason": "误打的卡需要作废这条补卡"}, [])

    assert route.called and result.payload["correctionId"] == "corr-2"


async def test_revoke_lookup_failures_name_what_was_found(mock_api):
    mock_employee(mock_api)
    by_employee = mock_api.get("/api/attendance/corrections/by-employee/e1")
    params = {"employee": "张三", "date": "2026-08-04", "reason": "误操作，需要撤销这条"}

    # 同一天多条生效中的纠正：列出来让 HR 挑
    other = {**ACTIVE_EXCUSE, "id": "corr-2", "kind": 0, "detail": "补打卡 09:00"}
    by_employee.mock(return_value=httpx.Response(200, json={"items": [ACTIVE_EXCUSE, other]}))
    with pytest.raises(ResolveError) as err:
        await REGISTRY["correction_revoke"].preview(api(), "tok", params, [])
    assert "豁免当天判定" in str(err.value) and "补打卡 09:00" in str(err.value)

    # 这天没有生效中的：列出本周期的纠正
    revoked = {**ACTIVE_EXCUSE, "id": "corr-3", "status": 1, "kind": 1, "dateFrom": "2026-08-10", "dateTo": "2026-08-10", "detail": "作废打卡 18:30"}
    by_employee.mock(return_value=httpx.Response(200, json={"items": [revoked]}))
    with pytest.raises(ResolveError) as err:
        await REGISTRY["correction_revoke"].preview(api(), "tok", params, [])
    assert "这天没有生效中的纠正" in str(err.value) and "08-10" in str(err.value)


async def test_revoke_looks_up_corrections_within_the_period_bounds(mock_api):
    mock_employee(mock_api)
    mock_period_for_date(mock_api, {"code": "2026-10", "dateFrom": "2026-09-26", "dateTo": "2026-10-25", "status": 0})
    route = mock_api.get("/api/attendance/corrections/by-employee/e1").mock(return_value=httpx.Response(200, json={"items": []}))

    with pytest.raises(ResolveError):
        await REGISTRY["correction_revoke"].preview(api(), "tok", {"employee": "张三", "date": "2026-09-27", "reason": "误操作，需要撤销这条"}, [])
    q = route.calls.last.request.url.params
    assert q["from"] == "2026-09-26" and q["to"] == "2026-10-25"

    with pytest.raises(ResolveError, match="不在任何周期里"):
        await REGISTRY["correction_revoke"].preview(api(), "tok", {"employee": "张三", "date": "2026-12-01", "reason": "误操作，需要撤销这条"}, [])


async def test_correction_submits_multipart_form_and_revoke_posts_json(mock_api):
    create = mock_api.post("/api/attendance/corrections").mock(
        return_value=httpx.Response(200, json={"id": "c1", "kind": 3, "dateFrom": "2026-08-04", "dateTo": "2026-08-04", "detail": "豁免当天判定"}))
    revoke = mock_api.post("/api/attendance/corrections/corr-1/revoke").mock(
        return_value=httpx.Response(200, json={"id": "corr-1", "status": 1, "dateFrom": "2026-08-04", "dateTo": "2026-08-04", "detail": "豁免当天判定"}))

    payload = {"fields": {"EmployeeId": "e1", "Kind": 3, "DateFrom": "2026-08-04", "DateTo": "2026-08-04", "Reason": "系统故障导致漏打卡", "ExcusedFlags": 16}}
    created = await REGISTRY["correction_excuse_day"].execute(api(), "tok", payload)
    revoked = await REGISTRY["correction_revoke"].execute(api(), "tok", {"correctionId": "corr-1", "reason": "误操作，需要撤销这条豁免"})

    request = create.calls.last.request
    assert request.headers["content-type"].startswith("multipart/form-data")
    assert b'name="Kind"' in request.content and b'name="Reason"' in request.content
    assert created["id"] == "c1"
    request = revoke.calls.last.request
    assert request.headers["content-type"] == "application/json"
    assert json.loads(request.content) == {"reason": "误操作，需要撤销这条豁免"}
    assert revoked["status"] == 1


async def test_confirm_preview_sends_dates_or_the_whole_period(mock_api):
    mock_employee(mock_api)
    route = mock_api.post("/api/attendance/corrections/confirm/preview").mock(return_value=httpx.Response(200, json=CONFIRM_PREVIEW))
    kind = REGISTRY["correction_confirm"]

    result = await kind.preview(api(), "tok", {"employee": "张三", "period": "2026-08", "dates": ["2026-08-04", "2026-08-06"], "reason": CONFIRM_REASON}, [])
    assert result.block_reason == "" and "数字不变" in result.text_summary
    assert json.loads(route.calls.last.request.content) == {
        "employeeId": "e1", "periodCode": "2026-08", "dates": ["2026-08-04", "2026-08-06"], "reason": CONFIRM_REASON}
    assert result.payload["body"]["periodCode"] == "2026-08"

    whole = await kind.preview(api(), "tok", {"employee": "张三", "period": "2026-08", "reason": CONFIRM_REASON}, [])
    assert "dates" not in json.loads(route.calls.last.request.content) and "dates" not in whole.payload["body"]


async def test_confirm_without_period_takes_it_from_the_first_date(mock_api):
    mock_employee(mock_api)
    mock_period_for_date(mock_api, {"code": "2026-10", "dateFrom": "2026-09-26", "dateTo": "2026-10-25", "status": 0})
    route = mock_api.post("/api/attendance/corrections/confirm/preview").mock(return_value=httpx.Response(200, json=CONFIRM_PREVIEW))

    await REGISTRY["correction_confirm"].preview(api(), "tok", {"employee": "张三", "dates": ["2026-09-27"], "reason": CONFIRM_REASON}, [])

    body = json.loads(route.calls.last.request.content)
    assert body["periodCode"] == "2026-10" and body["dates"] == ["2026-09-27"]


async def test_confirm_revoke_preview_counts_and_names_confirmers(mock_api):
    mock_employee(mock_api)
    route = mock_api.post("/api/attendance/corrections/confirm/revoke/preview").mock(return_value=httpx.Response(200, json=REVOKE_PREVIEW))

    result = await REGISTRY["correction_confirm_revoke"].preview(api(), "tok", {"employee": "张三", "period": "2026-08", "reason": REVOKE_REASON}, [])

    assert result.block_reason == "" and "未复核" in result.text_summary
    assert json.loads(route.calls.last.request.content) == {"employeeId": "e1", "periodCode": "2026-08", "reason": REVOKE_REASON}
    assert result.payload["body"]["periodCode"] == "2026-08"
    assert result.structured["revocableCount"] == 2 and result.structured["skippedCount"] == 2

    # 确认时刻按租户时区出日期；确认人不详的单独计
    route.mock(return_value=httpx.Response(200, json={"revocable": [
        {"date": "2026-08-04", "verdict": "缺下班卡", "confirmedByName": None, "confirmedAtUtc": "2026-08-20T01:00:00Z"},
        {"date": "2026-08-06", "verdict": "迟到 12 分钟", "confirmedByName": "李四", "confirmedAtUtc": "2026-08-20T16:30:00Z"}], "skipped": []}))
    result = await REGISTRY["correction_confirm_revoke"].preview(api(), "tok", {"employee": "张三", "period": "2026-08", "reason": REVOKE_REASON}, [])
    assert "李四，08-21 确认" in result.text_summary and "确认人不详" in result.text_summary


async def test_confirm_preview_says_shift_mismatch_days_will_count_by_schedule(mock_api):
    # 班次不符的天确认后改按排班计入判罚，不能说「数字不变」；整期确认跳过它们时要说出原因
    mock_employee(mock_api)
    mock_api.post("/api/attendance/corrections/confirm/preview").mock(return_value=httpx.Response(200, json={
        "confirmable": [{"date": "2026-08-14", "verdict": "迟到 7 分钟", "confirmsSchedule": True},
                        {"date": "2026-08-15", "verdict": "缺下班卡", "confirmsSchedule": False}],
        "skipped": [{"date": "2026-08-16", "reason": 4}]}))

    result = await REGISTRY["correction_confirm"].preview(api(), "tok", {"employee": "张三", "period": "2026-08", "reason": CONFIRM_REASON}, [])

    assert "8/14 迟到 7 分钟（确认排班，改按排班计入）" in result.text_summary
    assert "8/16 班次与打卡不符" in result.text_summary
