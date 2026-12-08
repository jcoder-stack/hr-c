import pytest

from hrc_mcp import metrics
from .tools.fixtures import VIEW, _day, _segment

NAMES = {"ActualAttendanceDays": "实际出勤", "LateMinutes": "迟到", "LeaveHours": "请假时长"}


def test_parse_metric_accepts_key_or_chinese():
    assert metrics.parse_metric("实际出勤", NAMES) == "ActualAttendanceDays" and metrics.parse_metric("latEminutes", NAMES) == "LateMinutes"
    assert metrics.parse_metric("加班", NAMES) is None
    assert metrics.parse_metric("缺卡次数", {"MissingPunchCount": "缺卡"}) == "MissingPunchCount"


def test_actual_attendance_breakdown_uses_backend_definition():
    m = metrics.METRICS["ActualAttendanceDays"]
    assert m.value(VIEW) == 18.5
    lines = m.breakdown(VIEW, None)
    assert "已核算 20 天 − 旷工 1.19 天 − 请假 1 天 = 18.5 天" in lines[0]
    assert any("17.81" in l for l in lines) and any("1 个工作日未核算" in l for l in lines)


def test_actual_attendance_breakdown_subtracts_pending():
    view = {"summary": {**VIEW["summary"], "scheduledDays": 27, "calculatedDays": 27, "absentDays": 0, "leaveDays": 0,
                        "shiftMismatchPendingDays": 16, "actualWorkDays": 11}, "days": []}
    lines = metrics.METRICS["ActualAttendanceDays"].breakdown(view, None)
    assert "班次不符待处理 16 天 = 11 天" in lines[0] and not any("四舍五入" in l for l in lines)


@pytest.mark.parametrize("key", ["WorkMinutes", "LeaveHours", "OutingHours", "BusinessTripDays"])
def test_hours_breakdowns_say_pending_days_are_not_counted(key):
    view = {"summary": {**VIEW["summary"], "shiftMismatchPendingDays": 16}, "days": []}
    assert any("另有 16 天班次与打卡不符待处理，未计入" in l for l in metrics.METRICS[key].breakdown(view, None))
    assert not any("待处理" in l for l in metrics.METRICS[key].breakdown(VIEW, None))


def test_breakdowns_do_not_present_pending_days_as_counted():
    pending = dict(issueFlags=32, totalWorkMinutes=600, leaveMinutes=240, outingMinutes=60, businessTripMinutes=480)
    view = {"summary": {**VIEW["summary"], "calculatedDays": 3, "shiftMismatchPendingDays": 1},
            "days": [_day("03", **pending), _day("04", totalWorkMinutes=0, leaveMinutes=480), _day("05", totalWorkMinutes=480)]}
    work = metrics.METRICS["WorkMinutes"].breakdown(view, None)
    assert work[0] == "已核算 3 天中 2 天的班内净工时之和"
    assert any(l.startswith("工时为 0 的已核算工作日：08-04") and "08-03" not in l for l in work)
    for key, word in (("LeaveHours", "请假"), ("OutingHours", "外出"), ("BusinessTripDays", "出差")):
        lines = metrics.METRICS[key].breakdown(view, None)
        assert any(l.startswith(f"08-03 {word}") and l.endswith("（待处理，未计入）") for l in lines)
    assert any(l == "08-04 请假 8 小时" for l in metrics.METRICS["LeaveHours"].breakdown(view, None))


def test_pending_item_is_omitted_when_zero():
    assert "待处理" not in metrics.METRICS["ActualAttendanceDays"].breakdown(VIEW, None)[0]


def test_late_breakdown_lists_folded_days_separately():
    m = metrics.METRICS["LateMinutes"]
    assert m.value(VIEW) == 0
    assert any("08-04" in l and "折算为旷工" in l for l in m.breakdown(VIEW, None))


def test_missing_punch_and_leave_and_absence():
    assert metrics.METRICS["MissingPunchCount"].value(VIEW) == 2
    assert metrics.METRICS["LeaveHours"].value(VIEW) == 8
    absent = metrics.METRICS["AbsentMinutes"].breakdown(VIEW, None)
    assert any("08-04" in l and "折算" in l for l in absent) and any("08-10" in l and "全天无卡无假" in l for l in absent)


def test_convert_between_minutes_and_hours_only():
    assert metrics.convert(1.5, "小时", "分钟") == 90 and metrics.convert(90, "分钟", "小时") == 1.5
    with pytest.raises(ValueError):
        metrics.convert(1, "天", "分钟")


def _count_view() -> dict:
    two_segments = [
        {**_segment("05", late=12, early=7), "index": 0},
        {**_segment("05", late=0, early=0), "index": 1},
        {**_segment("05", late=5, early=0), "index": 2},
    ]
    days = [_day("03", segments=[_segment("03", late=20, early=0)]),
            _day("05", segments=two_segments[::-1]),
            _day("06", segments=[_segment("06", early=15)])]
    return {"summary": {"lateCount": 3, "earlyLeaveCount": 2}, "days": days}


def test_count_metrics_list_each_segment_and_total():
    view = _count_view()
    late, early = metrics.METRICS["LateCount"], metrics.METRICS["EarlyLeaveCount"]
    assert late.value(view) == 3 and early.value(view) == 2
    lines = late.breakdown(view, None)
    assert len(lines) == 4 and "3 次" in lines[-1]
    for line, facts in zip(lines, [("08-03", "第 1 段", "20 分"), ("08-05", "第 1 段", "12 分"), ("08-05", "第 3 段", "5 分")]):
        assert all(f in line for f in facts), line
    assert "2 次" in early.breakdown(view, None)[-1]


def test_count_total_line_follows_summary():
    assert len(metrics.METRICS["LateCount"].breakdown(VIEW, None)) == 1
    m = metrics.METRICS["LateCount"]
    view = _count_view()
    view["summary"]["lateCount"] = 5
    total = m.breakdown(view, None)[-1]
    assert "5 次" in total and "3 次" in total
    del view["summary"]["lateCount"]
    assert "3 次" in m.breakdown(view, None)[-1]
