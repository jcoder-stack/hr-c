import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import employee_records
from .fixtures import BASE, EMPLOYEE, mock_employee
from ..schema_check import assert_matches_output_schema

PERIOD = {"code": "2026-09", "dateFrom": "2026-08-26", "dateTo": "2026-09-25", "status": 0}
_KINDS = ("leave", "outing", "business-trip", "makeup")


def _req(rid: str, status: int = 0, **fields) -> dict:
    return {"id": rid, "employeeId": "e1", "status": status, "reason": f"事由{rid}", "approvalComment": None, **fields}


def _items(*items: dict) -> httpx.Response:
    return httpx.Response(200, json={"items": list(items), "totalCount": len(items)})


def _applied(rid: str, minutes: int, days: float | None = None, kind: int = 0) -> dict:
    """effectiveDays 缺省按 480 分钟一天折算，与后端的 DayShare 一致（半天假 0.5）。"""
    return {"requestId": rid, "kind": kind, "leaveType": 2 if kind == 0 else None, "effectiveMinutes": minutes,
            "effectiveDays": minutes / 480 if days is None else days}


def _day(day: str, *applied: dict, calculated: bool = True, kind: int = 0, issue_flags: int = 0) -> dict:
    return {"date": f"{day}T00:00:00", "kind": kind, "calculated": calculated, "issueFlags": issue_flags, "appliedRequests": list(applied)}


def _mock(mock_api, *, leave=(), outing=(), trip=(), makeup=(), corrections=(), fail: tuple[str, ...] = (),
          days=(), period_view_fails=False):
    view = mock_api.get("/api/attendance/periods/2026-09/employees/e1").mock(
        return_value=httpx.Response(500, json={"error": {"message": "后端暂时不可用"}}) if period_view_fails
        else httpx.Response(200, json={"days": list(days)}))
    mock_api.get(f"/api/attendance/periods/{PERIOD['code']}").mock(return_value=httpx.Response(200, json=PERIOD))
    mock_employee(mock_api)
    error = httpx.Response(500, json={"error": {"code": "Attendance:010399", "message": "后端暂时不可用"}})
    routes = {"period-view": view}
    for kind, rows in zip(_KINDS, (leave, outing, trip, makeup)):
        routes[kind] = mock_api.get(f"/api/attendance/{kind}-requests").mock(return_value=error if kind in fail else _items(*rows))
    routes["corrections"] = mock_api.get("/api/attendance/corrections/by-employee/e1").mock(
        return_value=error if "corrections" in fail else httpx.Response(200, json={"items": list(corrections)}))
    return routes


async def _run(**arguments):
    return await employee_records.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-09", **arguments})


async def test_requests_and_corrections_share_one_timeline_ordered_by_start_date(mock_api):
    routes = _mock(
        mock_api,
        leave=[_req("l1", leaveType=2, dateFrom="2026-09-03T00:00:00", dateTo="2026-09-04T00:00:00", statedText="2 天")],
        outing=[_req("o1", dateFrom="2026-09-03", dateTo="2026-09-03", statedText="2 小时", location="客户现场")],
        trip=[_req("t1", dateFrom="2026-08-28", dateTo="2026-08-29", statedText="2 天", destination="上海")],
        makeup=[_req("m1", date="2026-09-03", slotText="上班卡", punchTimeUtc="2026-09-03T00:30:00Z")],
        corrections=[{"id": "c1", "kind": 0, "status": 0, "dateFrom": "2026-09-03", "dateTo": "2026-09-03", "reason": "设备故障",
                      "punchAtLocal": "2026-09-03T08:30:00"},
                     {"id": "c2", "kind": 3, "status": 0, "dateFrom": "2026-08-27", "dateTo": "2026-08-27", "reason": "停电"}],
    )

    out = await _run()

    assert out.is_error is False
    items = out.structured["items"]
    assert [(i["date"], i["kind"]) for i in items] == [
        ("2026-08-27", "纠正"), ("2026-08-28", "出差"),
        ("2026-09-03", "请假"), ("2026-09-03", "外出"), ("2026-09-03", "补卡"), ("2026-09-03", "纠正"),
    ]
    assert items[2]["dateTo"] == "2026-09-04" and "事假" in items[2]["detail"] and "2 天" in items[2]["detail"]
    assert "上班卡" in items[4]["detail"]
    assert "补打卡" in items[5]["detail"] and items[5]["status"] == "有效"
    assert out.structured["employee"] == "zhangsan"
    for kind in _KINDS:
        assert routes[kind].calls.last.request.url.params["From"] == "2026-08-26"
        assert routes[kind].calls.last.request.url.params["To"] == "2026-09-25"


async def test_approved_pending_and_ineffective_are_three_states_counted_apart(mock_api):
    _mock(
        mock_api,
        leave=[_req("l1", status=0, leaveType=1, dateFrom="2026-09-01", dateTo="2026-09-01", statedText="1 天", approvalComment="同意"),
               _req("l2", status=1, leaveType=1, dateFrom="2026-09-02", dateTo="2026-09-02", statedText="1 天"),
               _req("l3", status=3, leaveType=2, dateFrom="2026-09-05", dateTo="2026-09-05", statedText="4 小时",
                    approvalComment="人手不够"),
               _req("l4", status=2, leaveType=2, dateFrom="2026-09-08", dateTo="2026-09-08", statedText="4 小时")],
        corrections=[{"id": "c1", "kind": 1, "status": 1, "dateFrom": "2026-09-10", "dateTo": "2026-09-10", "reason": "误打",
                      "revokedReason": "录错人"}],
    )

    out = await _run()

    by_id = {i["date"]: i for i in out.structured["items"]}
    assert [by_id[d]["state"] for d in ("2026-09-01", "2026-09-02", "2026-09-05", "2026-09-08", "2026-09-10")] == [
        "effective", "ineffective", "ineffective", "pending", "ineffective"]
    assert by_id["2026-09-08"]["status"] == "审批中"
    assert by_id["2026-09-10"]["status"] == "已撤销"
    assert out.structured["counts"]["请假"] == {"total": 4, "ineffective": 2, "pending": 1, "hrAdded": 0}
    assert out.structured["counts"]["纠正"] == {"total": 1, "ineffective": 1, "pending": 0, "hrAdded": 0}
    # 审批意见只在驳回时是理由
    assert "驳回意见：人手不够" in by_id["2026-09-05"]["detail"]
    assert "同意" not in by_id["2026-09-01"]["detail"]


async def test_kinds_filter_calls_only_the_chosen_endpoint(mock_api):
    routes = _mock(mock_api, makeup=[_req("m1", date="2026-09-03", slotText=None, punchTimeUtc="2026-09-03T00:30:00Z")])

    out = await _run(kinds=["补卡"])

    assert routes["makeup"].called
    assert not any(routes[k].called for k in ("leave", "outing", "business-trip", "corrections"))
    assert set(out.structured["counts"]) == {"补卡"}
    assert not routes["period-view"].called and "计入本周期的天数没取到" not in out.text


async def test_one_failed_kind_leaves_the_rest_and_says_what_is_missing(mock_api):
    _mock(mock_api, makeup=[_req("m1", date="2026-09-03", slotText="上班卡")], fail=("corrections",))

    out = await _run()

    assert out.is_error is False
    assert out.structured["failed"] == ["纠正", "确认无误"]
    assert "纠正" not in out.structured["counts"] and "确认无误" not in out.structured["counts"]
    assert [i["kind"] for i in out.structured["items"]] == ["补卡"]
    assert "Attendance:" not in out.text

    _mock(mock_api, fail=(*_KINDS, "corrections"))
    out = await _run()
    assert out.is_error is True and "Attendance:" not in out.text


async def test_no_records_says_so(mock_api):
    _mock(mock_api)

    out = await _run()

    assert out.is_error is False
    assert out.structured["items"] == []


async def test_two_people_matching_the_name_stops_without_guessing(mock_api):
    other = {**EMPLOYEE, "id": "e2", "externalIds": [{"provider": 0, "value": "zhangsan2"}]}
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [EMPLOYEE, other], "totalCount": 2}))
    requests = mock_api.get("/api/attendance/leave-requests")

    out = await employee_records.run(HrcApi(BASE), "tok", {"employee": "张三", "period": "2026-09"})

    assert out.is_error is True
    assert "zhangsan" in out.text and "zhangsan2" in out.text
    assert not requests.called


async def test_unknown_period_is_a_tool_error(mock_api):
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-13").mock(return_value=httpx.Response(404, json={"error": {"message": "不存在"}}))

    out = await employee_records.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-13"})

    assert out.is_error is True
    assert "2026-13" in out.text


async def test_hr_added_requests_are_marked_and_counted_apart(mock_api):
    _mock(mock_api, leave=[_req("l1", leaveType=2, dateFrom="2026-09-03", dateTo="2026-09-03", statedText="8小时", correctionId="c9"),
                           _req("l2", leaveType=2, dateFrom="2026-09-04", dateTo="2026-09-04", statedText="8小时")])

    out = await _run()

    first, second = out.structured["items"]
    assert first["hrAdded"] is True and second["hrAdded"] is False
    assert out.structured["counts"]["请假"]["hrAdded"] == 1


async def test_records_lists_confirm_apart_and_can_pick_confirm_only(mock_api):
    routes = _mock(mock_api, corrections=[
        {"id": "c1", "kind": 0, "status": 0, "dateFrom": "2026-09-03", "dateTo": "2026-09-03", "reason": "设备故障", "detail": "补上班卡 08:52"},
        {"id": "c2", "kind": 4, "status": 0, "dateFrom": "2026-09-04", "dateTo": "2026-09-04", "reason": "核对过打卡原始记录", "detail": "确认无误：缺下班卡"},
        {"id": "c3", "kind": "Confirm", "status": 1, "dateFrom": "2026-09-05", "dateTo": "2026-09-05", "reason": "核对过打卡原始记录",
         "detail": "确认无误：缺下班卡", "revokedBy": None,
         "revokedReason": "判定已变化（确认时：缺下班卡；现在：迟到 10 分钟、早退 10 分钟、旷工 30 分钟），确认失效"}])

    out = await _run()

    counts = out.structured["counts"]
    assert counts["纠正"] == {"total": 1, "ineffective": 0, "pending": 0, "hrAdded": 0}
    assert counts["确认无误"] == {"total": 2, "ineffective": 1, "pending": 0, "hrAdded": 0}
    assert "补上班卡 08:52" in out.structured["items"][0]["detail"]
    confirms = [i for i in out.structured["items"] if i["kind"] == "确认无误"]
    assert confirms[0]["detail"].startswith("确认无误：缺下班卡") and "纠正：确认无误" not in confirms[0]["detail"]
    assert confirms[1]["status"] == "已撤销"
    # 系统撤销的理由完整保留，不按事由的长度截断
    revoked = confirms[1]["detail"]
    assert "判定已变化" in revoked and "迟到 10 分钟" in revoked and "旷工 30 分钟" in revoked

    leave_calls = routes["leave"].call_count
    out = await _run(kinds="确认无误")
    assert [i["kind"] for i in out.structured["items"]] == ["确认无误", "确认无误"]
    assert routes["leave"].call_count == leave_calls


_CROSS = dict(leaveType=2, dateFrom="2026-09-29", dateTo="2026-10-06", statedText="6 天")


def _period_ends_09_30(mock_api):
    mock_api.get("/api/attendance/periods/2026-09").mock(
        return_value=httpx.Response(200, json={**PERIOD, "dateFrom": "2026-09-26", "dateTo": "2026-09-30"}))


async def test_cross_period_request_share_line(mock_api):
    _mock(mock_api, leave=[_req("l1", **_CROSS)],
          days=[_day("2026-09-28"), _day("2026-09-29", _applied("l1", 480)), _day("2026-09-30", _applied("l1", 480))])
    _period_ends_09_30(mock_api)

    out = await _run()

    item = out.structured["items"][0]
    assert item["crossPeriod"] is True and "6 天" in item["detail"]
    assert item["inPeriod"] == {"days": ["2026-09-29", "2026-09-30"], "dayCount": 2, "minutes": 960, "uncalculatedDays": 0, "shiftMismatchPendingDays": 0, "calculated": True}
    assert out.structured["inPeriod"]["请假"] == {"dayCount": 2, "minutes": 960, "uncalculatedDays": 0, "shiftMismatchPendingDays": 0}
    assert "还没核算" not in out.text


async def test_two_requests_same_day_split_by_request(mock_api):
    _mock(mock_api,
          leave=[_req("l1", leaveType=2, dateFrom="2026-09-03", dateTo="2026-09-03", statedText="4 小时"),
                 _req("l2", leaveType=1, dateFrom="2026-09-03", dateTo="2026-09-04", statedText="12 小时")],
          days=[_day("2026-09-03", _applied("l1", 240), _applied("l2", 240)), _day("2026-09-04", _applied("l2", 240))])

    out = await _run()

    first, second = out.structured["items"]
    assert (first["inPeriod"]["dayCount"], first["inPeriod"]["minutes"]) == (0.5, 240) and "crossPeriod" not in first
    assert (second["inPeriod"]["dayCount"], second["inPeriod"]["minutes"]) == (1, 480)
    assert out.structured["inPeriod"]["请假"] == {"dayCount": 1.5, "minutes": 720, "uncalculatedDays": 0, "shiftMismatchPendingDays": 0}
    assert "其中计入" not in out.text


async def test_shift_mismatch_pending_days_are_not_counted_like_the_monthly_report(mock_api):
    _mock(mock_api, leave=[_req("l1", leaveType=2, dateFrom="2026-09-03", dateTo="2026-09-04", statedText="12 小时")],
          days=[_day("2026-09-03", _applied("l1", 240), issue_flags=32), _day("2026-09-04", _applied("l1", 480))])

    out = await _run()

    share = out.structured["items"][0]["inPeriod"]
    assert (share["days"], share["dayCount"], share["minutes"], share["shiftMismatchPendingDays"]) == (["2026-09-04"], 1, 480, 1)
    assert out.structured["inPeriod"]["请假"]["dayCount"] == 1
    share_line = next(l for l in out.text.splitlines() if "其中计入" in l)
    assert "9/4" in share_line and "9/3" not in share_line and "另有 1 天班次不符待处理，未计入" in share_line
    assert_matches_output_schema(employee_records.SPEC, out)


async def test_pending_request_has_no_share_and_is_never_annotated(mock_api):
    _mock(mock_api, leave=[_req("l1", status=1, **_CROSS), _req("l2", status=3, leaveType=2, dateFrom="2026-09-03", dateTo="2026-09-03")],
          days=[_day("2026-09-29", _adjusted("l1", 30, 60, 1, minimumMinutes=60))])

    out = await _run()

    assert all("inPeriod" not in i for i in out.structured["items"])
    assert "其中计入" not in out.text and "⚠" not in out.text
    assert out.structured["inPeriod"]["请假"] == {"dayCount": 0, "minutes": 0, "uncalculatedDays": 0, "shiftMismatchPendingDays": 0}


async def test_uncalculated_days_are_not_shown_as_zero_and_rest_days_do_not_count(mock_api):
    _mock(mock_api, leave=[_req("l1", **_CROSS)],
          days=[_day("2026-09-29", calculated=False), _day("2026-09-30", calculated=False), _day("2026-09-27", kind=1, calculated=False)])
    _period_ends_09_30(mock_api)
    out = await _run()
    assert out.structured["items"][0]["inPeriod"]["calculated"] is False
    assert "还没核算" in out.text and "共 0 天" not in out.text.split("③ 依据")[1]

    _mock(mock_api, leave=[_req("l1", **_CROSS)], days=[_day("2026-09-29", _applied("l1", 480)), _day("2026-09-30", calculated=False)])
    _period_ends_09_30(mock_api)
    out = await _run()
    assert out.structured["items"][0]["inPeriod"]["uncalculatedDays"] == 1

    _mock(mock_api, leave=[_req("l1", **_CROSS)], days=[_day("2026-09-29", _applied("l1", 480)), _day("2026-09-30", kind=1, calculated=False)])
    _period_ends_09_30(mock_api)
    out = await _run()
    assert out.structured["items"][0]["inPeriod"]["uncalculatedDays"] == 0 and "还没核算" not in out.text


async def test_period_view_failure_omits_shares(mock_api):
    _mock(mock_api, leave=[_req("l1", **_CROSS)], period_view_fails=True)

    out = await _run()

    assert out.is_error is False
    assert len(out.structured["items"]) == 1 and "inPeriod" not in out.structured["items"][0]
    assert "inPeriod" not in out.structured
    assert "计入本周期的天数没取到" in out.text and "Attendance:" not in out.text


def _adjusted(rid: str, raw: int, effective: int, *reasons: int, kind: int = 0, **adjustment) -> dict:
    return {**_applied(rid, effective, kind=kind), "rawMinutes": raw,
            "adjustment": {"reasons": list(reasons), "minimumMinutes": None, "roundingMinutes": None, "roundingMode": None, **adjustment}}


async def test_adjusted_requests_are_annotated_and_counted(mock_api):
    routes = _mock(
        mock_api,
        leave=[_req("l1", leaveType=2, dateFrom="2026-09-03", dateTo="2026-09-03", statedText="30 分"),
               _req("l2", leaveType=1, dateFrom="2026-09-04", dateTo="2026-09-04", statedText="8 小时"),
               _req("l3", leaveType=2, dateFrom="2026-09-05", dateTo="2026-09-05", statedText="30 分")],
        days=[_day("2026-09-03", _adjusted("l1", 30, 60, 1, minimumMinutes=60)),
              _day("2026-09-04", {**_applied("l2", 480), "rawMinutes": 480, "adjustment": None}),
              _day("2026-09-05", _adjusted("l3", 30, 60, 4))])

    out = await _run()

    first, second, third = out.structured["items"]
    assert first["adjustments"] == [{"date": "2026-09-03", "rawMinutes": 30, "effectiveMinutes": 60, "reason": "事假起步 1 小时"}]
    assert "adjustments" not in second and "adjustments" in third
    assert out.structured["adjustedCount"] == 2 and out.text.count("⚠") == 2
    # 现行口径推不出原因时只说推不出，不编原因
    assert "推不出原因" in out.text
    assert routes["period-view"].call_count == 1


async def test_fragmented_request_and_fractional_days_match_the_declared_schema(mock_api):
    _mock(mock_api,
          leave=[_req("l1", leaveType=2, dateFrom="2026-09-01", dateTo="2026-09-01", statedText="16:50 至 18:00"),
                 _req("l2", leaveType=1, dateFrom="2026-08-25", dateTo="2026-08-27", statedText="3 天")],
          corrections=[{"id": "c1", "kind": 0, "status": 0, "dateFrom": "2026-09-03", "dateTo": "2026-09-03", "reason": "设备故障"}],
          days=[_day("2026-09-01", _adjusted("l1", 67, 67, 6, startLocal="16:50", endLocal="18:00")), _day("2026-08-26", _applied("l2", 65, days=0.13))])

    out = await _run()

    assert "时刻零碎" in out.text and out.structured["adjustedCount"] == 1
    assert out.structured["inPeriod"]["请假"]["dayCount"] == 0.27
    assert_matches_output_schema(employee_records.SPEC, out)
