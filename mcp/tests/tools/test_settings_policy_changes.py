import json

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import apply_change, describe_config, preview_change

from ..schema_check import assert_matches_output_schema
from .test_preview_change import BASE

SETTINGS = {"defaultAttendanceGroupId": None, "scheduleHorizonMonths": 3, "scheduleHorizonAutoRoll": True, "periodStartDay": 1, "standardWorkdayMinutes": 480,
            "scheduleWindowToleranceHours": 4, "halfDaySplitTime": "12:00:00", "makeupAcceptanceDays": None, "requestAcceptanceDays": 5,
            "hrReportLateEarlyPenaltyThresholdMinutes": None, "hrReportLateEarlyPenaltyDays": None, "hrReportLateEarlyPenaltySecondThresholdMinutes": None,
            "hrReportLateEarlyPenaltySecondDays": None, "hrReportMakeupCountIncludesMissingCards": False, "hrReportFullAttendanceByWeekdayQuota": False,
            "hrRosterRootDepartment": None, "exemptHireDate": False, "exemptLeaveDate": False, "holidaysAutoFill": True, "consecutiveAbsenceHintDays": 3, "publicHolidayCountsAsAttendance": True,
            "halfDayByWorkMinutes": False, "multiSegmentWorkByOuterPunches": False, "segmentWorkByOnePunch": False, "deductRaisedLeaveFromWork": False, "scheduledDaysCoverWholePeriod": False,
            "scheduledDaysFollowGroupPattern": False, "leaveTypesCountedAsAttendance": [1], "leaveTypesCountedAsAttendanceGeneralHourly": [],
            "leaveTypesCountedAsAttendanceGeneralHourlyWeekday": [], "leaveTypesCountedAsAttendanceHourly": [], "leaveTypesCountedAsAttendancePiece": [],
            "saturdayOvertimePayTypes": []}
POLICIES = [{"id": "p1", "kind": 0, "leaveType": 2, "durationBasis": 0, "minimumMinutes": 0, "roundingMinutes": 0, "roundingMode": 0, "deductLunch": True, "unit": 0,
             "minimumHalfDays": 0, "countOutsideShift": False},
            {"id": "p2", "kind": 1, "leaveType": None, "durationBasis": 0, "minimumMinutes": 0, "roundingMinutes": 30, "roundingMode": 2, "deductLunch": False, "unit": 0,
             "minimumHalfDays": 0, "countOutsideShift": False}]


def _setup(mock_api, settings=SETTINGS):
    preview_change.STORE = apply_change.STORE = PreviewStore()
    mock_api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json=settings))
    mock_api.get("/api/attendance/request-policies").mock(return_value=httpx.Response(200, json={"items": POLICIES}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [{"id": "g1", "code": "G1", "name": "考勤组1"}], "totalCount": 1}))
    return (mock_api.put("/api/attendance/settings").mock(return_value=httpx.Response(204)),
            mock_api.put("/api/attendance/request-policies/p1").mock(return_value=httpx.Response(200, json=POLICIES[0])))


async def _preview(kind, params):
    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": kind, "params": params})
    assert_matches_output_schema(preview_change.SPEC, out)
    return out


async def test_describe_settings_lists_every_field_with_its_key(mock_api):
    _setup(mock_api)
    out = await describe_config.run(HrcApi(BASE), "tok", {"what": "settings"})
    keys = {f["key"] for f in out.structured["fields"]}
    assert {"segment_work_by_one_punch", "hr_report_late_early_penalty_days", "leave_types_counted_as_attendance", "consecutive_absence_hint_days", "exempt_leave_date"} <= keys
    assert "有打卡但缺卡的班段照算工时：关" in out.text and "MCP 不能改" not in out.text


async def test_settings_preview_lists_changes_with_how_they_take_effect_and_apply_overlays_fresh_values(mock_api):
    put, _ = _setup(mock_api)
    out = await _preview("settings_update", {"changes": {"segment_work_by_one_punch": True, "leave_types_counted_as_attendance": ["年假", "婚假"],
                                                         "makeup_acceptance_days": 5, "standard_workday_minutes": 480}})
    changes = {c["field"]: c for c in out.structured["impact"]["fieldChanges"]}
    # 没变的一项（标准工作日）不算改动
    assert set(changes) == {"segment_work_by_one_punch", "leave_types_counted_as_attendance", "makeup_acceptance_days"}
    assert (changes["segment_work_by_one_punch"]["from"], changes["segment_work_by_one_punch"]["to"]) == ("关", "开")
    assert changes["makeup_acceptance_days"]["from"].startswith("未设") and "重算" in changes["makeup_acceptance_days"]["effect"]
    assert "汇总" in changes["leave_types_counted_as_attendance"]["effect"] and out.structured["previewToken"]

    # 预览后别人改了一项不相干的设置：提交只覆盖这次改的项，那一项保留别人的新值
    mock_api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json={**SETTINGS, "periodStartDay": 26}))
    applied = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": out.structured["previewToken"]})
    sent = json.loads(put.calls.last.request.content)
    assert applied.structured["applied"] and sent["periodStartDay"] == 26 and sent["segmentWorkByOnePunch"] is True
    assert sent["leaveTypesCountedAsAttendance"] == [1, 6] and sent["makeupAcceptanceDays"] == 5
    assert "重算" in applied.text


async def test_settings_apply_refuses_when_the_same_field_changed_after_preview(mock_api):
    put, _ = _setup(mock_api)
    out = await _preview("settings_update", {"changes": {"segment_work_by_one_punch": True}})
    mock_api.get("/api/attendance/settings").mock(return_value=httpx.Response(200, json={**SETTINGS, "segmentWorkByOnePunch": True}))
    applied = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": out.structured["previewToken"]})
    assert applied.structured["applied"] is False and not put.called and "重新预览" in applied.text


@pytest.mark.parametrize("changes", [{"no_such": 1}, {"standard_workday_minutes": None}, {"exempt_hire_date": "也许"}, {"leave_types_counted_as_attendance": ["长假"]},
                                     {"half_day_split_time": "次日01:00"}, {"segment_work_by_one_punch": False}])
async def test_settings_bad_or_unchanged_values_are_refused_without_token(mock_api, changes):
    put, _ = _setup(mock_api)
    out = await _preview("settings_update", {"changes": changes})
    assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured and not put.called


async def test_settings_null_clears_nullable_values(mock_api):
    put, _ = _setup(mock_api)
    out = await _preview("settings_update", {"changes": {"request_acceptance_days": None, "default_attendance_group": "考勤组1"}})
    changes = {c["field"]: c for c in out.structured["impact"]["fieldChanges"]}
    assert changes["request_acceptance_days"]["to"].startswith("未设") and changes["default_attendance_group"]["to"] == "「考勤组1」"
    await apply_change.run(HrcApi(BASE), "tok", {"preview_token": out.structured["previewToken"]})
    sent = json.loads(put.calls.last.request.content)
    assert sent["requestAcceptanceDays"] is None and sent["defaultAttendanceGroupId"] == "g1"


@pytest.mark.parametrize("policy", ["请假·事假", "事假"])
async def test_request_policy_found_by_leave_type_and_whole_body_is_sent(mock_api, policy):
    _, put = _setup(mock_api)
    out = await _preview("request_policy_update", {"policy": policy, "changes": {"minimum_minutes": 60, "rounding_minutes": 30, "rounding_mode": "向上"}})
    assert out.structured["previewToken"] and "起步 60 分钟" in out.structured["impact"]["after"] and "不分版本" in out.text
    applied = await apply_change.run(HrcApi(BASE), "tok", {"preview_token": out.structured["previewToken"]})
    sent = json.loads(put.calls.last.request.content)
    assert (sent["kind"], sent["leaveType"], sent["minimumMinutes"], sent["roundingMinutes"], sent["roundingMode"], sent["deductLunch"]) == (0, 2, 60, 30, 0, True)
    assert "重算" in applied.text


@pytest.mark.parametrize("params", [
    {"policy": "年假", "changes": {"minimum_minutes": 60}},        # 没有这条口径：新建在界面
    {"policy": "外出", "changes": {"unit": "按天"}},               # 只有请假才有
    {"policy": "长假", "changes": {"minimum_minutes": 60}},
    {"policy": "事假", "changes": {"minimum_days": 2}},
    {"policy": "事假", "changes": {"minimum_minutes": 0}},         # 与现值相同
])
async def test_request_policy_problems_are_refused_without_token(mock_api, params):
    _, put = _setup(mock_api)
    out = await _preview("request_policy_update", params)
    assert out.structured["outcome"] == "refused" and "previewToken" not in out.structured and not put.called
