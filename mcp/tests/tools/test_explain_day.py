import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import explain_day
from .fixtures import BASE, DAY_07, VIEW, mock_employee, mock_period, mock_period_for_date
from ..schema_check import assert_matches_output_schema

GROUP = {"id": "g1", "name": "大小周考勤", "lateAbsenceGraceMinutes": 60, "lateAbsenceStepMinutes": 1, "earlyLeaveAbsenceGraceMinutes": None, "earlyLeaveAbsenceStepMinutes": None,
         "makeupDeadlineHours": 168, "generateIssues": True, "settlementMode": 0, "workPattern": {"shiftId": "s1"}}
SHIFT = {"id": "s1", "name": "弹性 08:00-09:00 到", "type": 1, "lateToleranceMinutes": 0, "earlyLeaveToleranceMinutes": 0, "flexInStart": "08:00:00", "flexInEnd": "09:00:00", "segments": []}


@pytest.fixture(autouse=True)
def _fresh_period(mock_api):
    mock_period(mock_api)
    mock_period_for_date(mock_api)


def _wire(mock_api, view=VIEW, group=GROUP):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=view))
    mock_api.get("/api/attendance/schedules/resolve").mock(return_value=httpx.Response(200, json={"attendanceGroupId": group["id"], "shiftId": "s1", "assignmentSource": 0, "kind": 0}))
    mock_api.get(f"/api/attendance/attendance-groups/{group['id']}").mock(return_value=httpx.Response(200, json=group))
    mock_api.get("/api/attendance/shifts/s1").mock(return_value=httpx.Response(200, json=SHIFT))


async def _explain(day: str):
    return await explain_day.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "date": day})


def _with_day(day_date: str, **overrides) -> dict:
    return {**VIEW, "days": [{**d, **overrides} if d["date"] == day_date else d for d in VIEW["days"]]}


async def test_folded_late_is_explained_with_live_thresholds(mock_api):
    _wire(mock_api)

    out = await _explain("2026-08-04")

    t = out.text
    assert out.is_error is False and "2026-08-04" in t
    assert "旷工 1 小时 30 分" in t and "迟到宽限 60 分钟" in t and "168 小时" in t
    assert out.structured["verdict"]["absentMinutes"] == 90 and out.structured["verdict"]["foldedLateMinutes"] == 90
    step = t.split("④ 下一步")[1]
    assert "折算阶梯" in step and "correction_add_request" in step and "后重算" not in step
    assert out.structured["adjustments"] == []
    assert_matches_output_schema(explain_day.SPEC, out)


async def test_rest_day_and_uncalculated_day_are_said_plainly(mock_api):
    _wire(mock_api)

    rest = await _explain("2026-08-06")
    pending = await _explain("2026-08-07")

    assert "休息日" in rest.text
    assert "还没有核算结果" in pending.text


async def test_presumed_present_day_skips_late_analysis_keeps_non_punch_warnings_and_names_its_own_group(mock_api):
    # summary.attendanceGroupName 是覆盖整个周期最多的组，这天实际所在的组以排班解析为准
    _wire(mock_api, _with_day("2026-08-03", settlementMode=2, warnings=["RequestExpired"]), group={**GROUP, "id": "g2", "name": "全勤推定组"})

    out = await _explain("2026-08-03")

    t = out.text
    assert "考勤组「全勤推定组」全勤推定" in t and "大小周考勤」全勤推定" not in t
    assert "迟到折算旷工" not in t and "记迟到" not in t
    assert "08:20" in t  # 打卡如实显示，不因全勤推定隐去
    assert "假勤申请晚于核算截止，未计入" in t


async def test_corrected_day_reports_effective_and_raw(mock_api):
    _wire(mock_api)

    out = await _explain("2026-08-12")

    assert "人工纠正" in out.text and "原算" in out.text and "旷工 8 小时" in out.text
    assert "correction_revoke" in out.text.split("④ 下一步")[1]


async def test_missing_permission_for_config_is_stated_not_guessed(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=VIEW))
    mock_api.get("/api/attendance/schedules/resolve").mock(return_value=httpx.Response(403, json={"error": {"code": None, "message": "forbidden"}}))

    out = await _explain("2026-08-05")

    assert out.is_error is False and "缺下班卡" in out.text and "阈值略" in out.text and "宽限" not in out.text


async def test_date_outside_the_view_is_an_error(mock_api):
    _wire(mock_api)

    out = await _explain("2026-08-20")

    assert out.is_error is True and "2026-08-20" in out.text


async def test_closed_period_day_says_frozen_not_recalculate(mock_api):
    closed = {**DAY_07, "calculatedReason": 2}
    _wire(mock_api, {**VIEW, "days": [closed if d["date"] == "2026-08-07" else d for d in VIEW["days"]]})

    out = await _explain("2026-08-07")

    assert "重算" not in out.text.split("④ 下一步")[1]
    assert "已定格" in out.text


async def test_period_is_the_one_containing_the_date_and_missing_period_is_said(mock_api):
    _wire(mock_api)
    mock_period_for_date(mock_api, {"code": "2026-10", "dateFrom": "2026-09-26", "dateTo": "2026-10-25", "status": 0})
    mock_period(mock_api, "2026-10")
    view = {**VIEW, "period": {**VIEW["period"], "code": "2026-10"}, "days": [{**VIEW["days"][0], "date": "2026-09-27"}]}
    route = mock_api.get("/api/attendance/periods/2026-10/employees/e1").mock(return_value=httpx.Response(200, json=view))

    await _explain("2026-09-27")
    none = await _explain("2026-12-01")

    assert route.called
    assert none.is_error is True and none.structured["outcome"] == "not_found" and "还没有周期" in none.text


_CONFIRM = {"kind": 4, "status": 0, "detail": "确认无误：缺下班卡", "reason": "核对过打卡原始记录", "creatorName": "HR管理员",
            "creationTime": "2026-08-20T02:00:00Z", "revokedBy": None, "revokedReason": None}


async def test_explain_day_mentions_confirmation(mock_api):
    _wire(mock_api, _with_day("2026-08-05", corrections=[_CONFIRM]))

    out = await _explain("2026-08-05")

    conclusion = out.text.split("② 结论")[1].split("③ 依据")[0]
    assert "缺下班卡" in conclusion and "已确认无误" in conclusion
    assert "已纠正" not in out.text
    assert out.structured["verdict"]["confirmed"] is True


async def test_invalidated_confirmation_is_explained_and_manually_revoked_is_not_mentioned(mock_api):
    reason = "判定已变化（确认时：缺下班卡；现在：早退 10 分钟），确认失效"
    _wire(mock_api, _with_day("2026-08-05", corrections=[{**_CONFIRM, "status": 1, "revokedReason": reason}]))
    stale = await _explain("2026-08-05")
    _wire(mock_api, _with_day("2026-08-05", corrections=[{**_CONFIRM, "status": 1, "revokedBy": "u1", "revokedReason": "点错了这一天"}]))
    revoked = await _explain("2026-08-05")

    assert reason in stale.text and "已确认无误" not in stale.text and stale.structured["verdict"]["confirmed"] is False
    assert "点错了这一天" not in revoked.text and "已确认无误" not in revoked.text


async def test_active_corrections_win_over_confirmation(mock_api):
    exempt = {"kind": 3, "status": 0, "detail": "豁免当天判定", "reason": "系统故障"}
    punch = {"kind": 0, "status": 0, "detail": "补下班卡 17:30", "reason": "忘打卡"}
    _wire(mock_api, _with_day("2026-08-12", corrections=[_CONFIRM, exempt]))
    exempted = await _explain("2026-08-12")
    _wire(mock_api, _with_day("2026-08-05", corrections=[_CONFIRM, punch]))
    punched = await _explain("2026-08-05")

    assert "豁免当天判定" in exempted.text and "已确认无误" not in exempted.text and exempted.structured["verdict"]["confirmed"] is False
    assert "已确认无误" not in punched.text


async def test_only_an_open_unreviewed_issue_suggests_confirming(mock_api):
    _wire(mock_api)
    unreviewed = await _explain("2026-08-05")
    normal = await _explain("2026-08-03")
    corrected = await _explain("2026-08-12")
    _wire(mock_api, _with_day("2026-08-05", corrections=[_CONFIRM]))
    confirmed = await _explain("2026-08-05")

    assert "correction_confirm" in unreviewed.text.split("④ 下一步")[1]
    for out in (confirmed, normal, corrected):
        assert "correction_confirm" not in out.text


async def test_adjusted_requests_get_a_reason(mock_api):
    minimum = {"requestId": "r1", "kind": 0, "leaveType": 2, "rawMinutes": 30, "effectiveMinutes": 60, "effectiveDays": 0.125,
               "adjustment": {"reasons": [1], "minimumMinutes": 60, "roundingMinutes": None, "roundingMode": None}}
    fragment = {"requestId": "r1", "kind": 0, "leaveType": 2, "rawMinutes": 67, "effectiveMinutes": 67, "effectiveDays": 0.14,
                "adjustment": {"reasons": [6], "minimumMinutes": None, "roundingMinutes": None, "roundingMode": None, "startLocal": "16:50", "endLocal": "18:00"}}
    _wire(mock_api, _with_day("2026-08-04", appliedRequests=[minimum]))
    raised = await _explain("2026-08-04")
    _wire(mock_api, _with_day("2026-08-04", appliedRequests=[fragment]))
    fragmented = await _explain("2026-08-04")

    assert raised.structured["adjustments"][0]["reason"] == "事假起步 1 小时"
    assert "hrc_list_employee_records" in raised.text
    # 计入时长与原时长相同也要标出时刻零碎
    assert "16:50–18:00" in fragmented.structured["adjustments"][0]["reason"]
    for out in (raised, fragmented):
        assert_matches_output_schema(explain_day.SPEC, out)


async def test_override_day_names_its_schedule_source(mock_api):
    _wire(mock_api)
    mock_api.get("/api/attendance/schedules").mock(return_value=httpx.Response(200, json={"items": [{"date": "2026-08-04", "decidedBy": 0}]}))

    out = await _explain("2026-08-04")

    assert out.structured["scheduleSource"] == "员工排班覆盖"


@pytest.mark.parametrize("minutes,hours,in_text", [(150, 2.5, True), (0, 0, False)])
async def test_day_overtime_is_in_the_verdict_and_in_the_text_only_when_positive(mock_api, minutes, hours, in_text):
    view = {**VIEW, "days": [{**d, "overtimeMinutes": minutes} if d["date"] == "2026-08-07" else d for d in VIEW["days"]]}
    _wire(mock_api, view)

    out = await _explain("2026-08-07")

    assert out.structured["verdict"]["overtimeHours"] == hours
    assert ("加班 2.5 小时" in out.text) is in_text


@pytest.mark.parametrize("code,text", [("OvertimeStartMissing", "班次没配加班起算时刻，加班未统计"),
                                       ("OvertimeTemplateMissing", "非工作日取不到可套用的固定班次，加班未统计"),
                                       ("OvertimeUnpaired", "非工作日的打卡配不成对，加班未统计")])
def test_overtime_warning_labels_match_backend_wording(code, text):
    from hrc_mcp.labels import label
    assert label("calc_warning", code) == text


CLERK = {"id": "c1", "kind": 7, "status": 0, "detail": "一线对账：以文员表为准（产品BA拉 记「8」）"}


def _clerk_day(**fields) -> dict:
    return {"correctionId": "c1", "corrections": [CLERK], "calculated": True, "issueFlags": 0, "absentMinutes": 0, "leaveMinutes": 0, "overtimeMinutes": 0,
            "totalWorkMinutes": 480, "rawFigures": {"issueFlags": 0, "absentMinutes": 0}, **fields}


@pytest.mark.parametrize("branch,fields", [
    ("workday", {"kind": 0}),
    ("non_workday", {"kind": 1, "totalWorkMinutes": 600, "overtimeMinutes": 120}),
    ("presumed_present", {"kind": 0, "settlementMode": 2}),
])
async def test_clerk_choice_is_said_first_with_adopted_figures_in_every_branch(mock_api, branch, fields):
    day = _clerk_day(**fields, **({"absentMinutes": 120, "leaveMinutes": 60} if branch == "workday" else {}))
    _wire(mock_api, _with_day("2026-08-07", **day))

    out = await _explain("2026-08-07")

    assert out.text.index("以文员表为准") < out.text.index("考勤组「")
    assert f"工时 {'10 小时' if branch == 'non_workday' else '8 小时'}" in out.text
    assert out.structured["verdict"]["clerkSheet"] is True
    if branch == "non_workday":
        assert "加班 2 小时" in out.text and out.text.count("加班 2 小时") == 1
    if branch == "workday":
        assert "旷工 2 小时" in out.text and "请假 1 小时" in out.text
    assert_matches_output_schema(explain_day.SPEC, out)


@pytest.mark.parametrize("fields", [{"kind": 0}, {"kind": 1}, {"kind": 0, "settlementMode": 2}])
async def test_day_without_clerk_choice_is_not_called_clerk_sheet(mock_api, fields):
    _wire(mock_api, _with_day("2026-08-07", **fields))

    out = await _explain("2026-08-07")

    assert "文员" not in out.text
    assert out.structured["verdict"]["clerkSheet"] is False


@pytest.mark.parametrize("linked,expected", [("c1", "以文员为准排上的班"), (None, "员工排班覆盖")])
async def test_override_made_by_clerk_choice_is_described_as_such(mock_api, linked, expected):
    _wire(mock_api, _with_day("2026-08-07", **_clerk_day(kind=0)))
    mock_api.get("/api/attendance/schedules").mock(return_value=httpx.Response(200, json={"items": [{"date": "2026-08-07", "decidedBy": 0}]}))
    mock_api.get("/api/attendance/schedule-overrides").mock(return_value=httpx.Response(200, json={"items": [{"id": "o1", "correctionId": linked}]}))

    out = await _explain("2026-08-07")

    assert out.structured["scheduleSource"] == expected
