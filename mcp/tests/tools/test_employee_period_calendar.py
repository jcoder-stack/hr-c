
import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import employee_period
from .fixtures import BASE, VIEW, _day, _segment, mock_employee, mock_period


@pytest.fixture(autouse=True)
def _fresh_period(mock_api):
    mock_period(mock_api)


async def _run(mock_api, view=VIEW, table=True):
    # 月历并进了「查看某月考勤」：整张表只在 table=true 时给
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=view))
    return await employee_period.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08", **({"table": True} if table else {})})


def _by_date(out) -> dict[str, dict]:
    return {d["date"]: d for d in out.structured["days"]}


async def test_every_date_of_the_period_gets_a_cell_classified_like_the_web_calendar(mock_api):
    out = await _run(mock_api)

    assert out.is_error is False
    s = out.structured
    assert [d["date"] for d in s["days"]] == [f"2026-08-{n:02d}" for n in range(1, 32)]
    assert s["firstWeekday"] == 6  # 2026-08-01 是周六
    days = _by_date(out)
    assert (days["2026-08-03"]["status"], days["2026-08-03"]["summary"]) == ("ok", "08:20–17:55")
    assert (days["2026-08-04"]["status"], days["2026-08-04"]["summary"], days["2026-08-04"]["detail"]) == ("issue", "旷工 1 小时 30 分", "迟到超过容忍按步长计旷工")
    assert (days["2026-08-05"]["status"], days["2026-08-05"]["detail"]) == ("issue", "工时 7.83 小时 · 第 2 段缺下班卡")
    assert (days["2026-08-06"]["status"], days["2026-08-06"]["summary"]) == ("rest", "休息日")
    assert (days["2026-08-07"]["status"], days["2026-08-07"]["summary"]) == ("pending", "未核算")
    assert (days["2026-08-10"]["summary"], days["2026-08-10"]["detail"]) == ("旷工 8 小时", "全天未打卡")
    assert (days["2026-08-11"]["status"], days["2026-08-11"]["summary"]) == ("leave", "请假 8 小时")
    assert days["2026-08-12"]["status"] == "ok" and days["2026-08-12"]["summary"] == "正常"
    assert days["2026-08-12"]["corrected"] is True and days["2026-08-12"]["correctedFrom"] == "旷工 8 小时"
    assert days["2026-08-01"]["status"] == "none" and days["2026-08-01"]["weekday"] == "周六"
    assert {k for k in s["legend"]} == {"issue", "warning", "leave", "ok", "rest", "pending", "none"}


async def test_late_on_a_leave_day_counts_as_warning_not_leave(mock_api):
    day = _day("03", segments=[_segment("03", check_in="08:40", check_out="12:00", late=40, flags=1)],
               lateMinutes=40, issueFlags=1, leaveMinutes=240)
    out = await _run(mock_api, {**VIEW, "days": [day]})

    cell = _by_date(out)["2026-08-03"]
    assert (cell["status"], cell["summary"], cell["detail"]) == ("warning", "迟到 40 分", "08:40–12:00")


async def test_weekend_workdays_are_marked_only_when_something_happened_and_holidays_name_their_kind(mock_api):
    days = [
        _day("01", absentMinutes=480, issueFlags=16),
        _day("02", leaveMinutes=240),
        _day("08", segments=[_segment("08", check_in="08:00", check_out="18:30")]),
        _day("04", absentMinutes=480, issueFlags=16),
        _day("06", kind=1, shiftName=None, calculated=False),
        _day("07", kind=2, shiftName=None, calculated=False),
    ]
    out = await _run(mock_api, {**VIEW, "days": days})

    flags = {c["date"][-2:]: c["weekendWorkday"] for c in out.structured["days"]}
    assert flags["01"] is True and flags["02"] is True
    assert flags["08"] is False and flags["04"] is False and flags["09"] is False and flags["06"] is False
    assert "上班日" in out.text and "法定节假日" in out.text


async def test_table_flag_decides_between_the_month_table_and_pointing_card_clients_at_the_card(mock_api):
    out = await _run(mock_api, table=False)

    assert "| 一 |" not in out.text and "| 一 |" not in out.app_text
    assert "用表格显示" in out.app_text and "用表格显示" not in out.text
    assert len(out.structured["days"]) == 31 and out.structured["headline"]

    out = await _run(mock_api)
    assert out.app_text is None and "| 一 |" in out.text


_CONFIRM = {"kind": 4, "status": 0, "detail": "确认无误：缺下班卡", "reason": "核对过打卡原始记录"}
_FIX = {"kind": 3, "status": 0, "detail": "豁免当天判定", "reason": "系统故障"}


def _view_with(**by_date) -> dict:
    return {**VIEW, "days": [{**d, **by_date[d["date"][8:]]} if d["date"][8:] in by_date else d for d in VIEW["days"]]}


async def test_confirmed_day_is_marked_confirmed_and_corrected_wins_on_the_same_day(mock_api):
    out = await _run(mock_api, _view_with(**{"05": {"corrections": [_CONFIRM]}}))

    cell = _by_date(out)["2026-08-05"]
    assert (cell["corrected"], cell["confirmed"], cell["correctedFrom"]) == (False, True, None)
    assert _by_date(out)["2026-08-12"]["confirmed"] is False

    both = await _run(mock_api, _view_with(**{"05": {"corrections": [_CONFIRM, _FIX]}}))

    cell = _by_date(both)["2026-08-05"]
    assert (cell["corrected"], cell["confirmed"]) == (True, False)


async def test_override_days_are_listed_under_the_table(mock_api):
    # 例外排班定的天不看日历与作息：表照原样，表下点名这些天，否则周日上班会被当成日历问题
    mock_api.get("/api/attendance/schedules").mock(return_value=httpx.Response(200, json={"items": [
        {"date": "2026-08-08", "decidedBy": 1}, {"date": "2026-08-03", "decidedBy": 3}]}))
    out = await _run(mock_api)
    assert _by_date(out)["2026-08-08"]["scheduleSource"] == "考勤组排班覆盖"
    assert _by_date(out)["2026-08-03"]["scheduleSource"] == "考勤组排班规律"
    assert "8/8（考勤组排班覆盖）" in out.text


async def test_schedule_source_unavailable_is_said_and_the_table_still_shows(mock_api):
    mock_api.get("/api/attendance/schedules").mock(return_value=httpx.Response(403, json={}))
    out = await _run(mock_api)
    assert "没取到" in out.text and "| 一 |" in out.text
    assert all(d["scheduleSource"] is None for d in out.structured["days"])


async def test_each_day_carries_the_actual_day_or_night_shift_from_the_punches(mock_api):
    # HR 问「他这个月哪几天上夜班」：按实际打卡配好的日 / 夜（后端算的）放进格子与月历表
    night = _day("03", actualShift={"label": 1, "startLocal": "19:49", "endLocal": "08:16", "endDayOffset": 1, "unpaired": []})
    view = {**VIEW, "days": [night if d["date"] == "2026-08-03" else d for d in VIEW["days"]]}

    out = await _run(mock_api, view)

    cell = _by_date(out)["2026-08-03"]
    assert (cell["actualShift"], cell["actualSpan"]) == ("夜", "19:49–08:16+1")
    assert _by_date(out)["2026-08-04"]["actualShift"] is None
    assert "3 ✅ 夜" in out.text


def test_summary_line_states_the_report_sheet_figures():
    from hrc_mcp.tools.employee_period import _report_line
    monthly = _report_line({"sheet": 0, "scheduledDays": 27, "actualDays": 22.5, "totalDays": 25.5, "absenceDays": 1.5, "penaltyDays": 0.5})
    assert "月薪" in monthly and "22.5" in monthly and "1.5" in monthly and "0.5" in monthly
    frontline = _report_line({"sheet": 1, "scheduledDays": 27, "actualDays": 24.46, "absenceDays": 2.54,
                              "weekdayScheduledDays": 22, "weekdayActualDays": 21.46, "weekdayAbsenceDays": 0.54, "penaltyDays": 0})
    assert "普工计时" in frontline and "21.46" in frontline and "24.46" in frontline and "折事假" not in frontline
    assert _report_line(None) == ""
