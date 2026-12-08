import pytest

from hrc_mcp import wecom_report as wr
from hrc_mcp.knowledge import KnowledgeBase


def _entry(id, metric, direction, authority="ours"):
    return {"id": id, "metric": metric, "category": "B", "status": "生效", "authority": authority, "direction": direction,
            "claim": "企微口径", "ours": "我们口径", "basis": "", "example": "", "caveat": ""}


@pytest.fixture
def kb(knowledge_dir):
    base = KnowledgeBase.load(knowledge_dir)
    base.entries = base.entries + [_entry("R950", "LeaveHours", "系统低"), _entry("R951", "LateMinutes", "系统迟到少")]
    return base


def _summary(**over):
    base = {"weComAccount": "a1", "scheduledDays": 21, "actualWorkDays": 20, "totalWorkMinutes": 9600, "lateMinutes": 0,
            "earlyLeaveMinutes": 0, "absentMinutes": 0, "missingCheckInCount": 0, "missingCheckOutCount": 0, "makeupCount": 0,
            "outingMinutes": 0, "businessTripMinutes": 0, "businessTripDays": 0, "settlementMode": 0, "leaveByType": []}
    return {**base, **over}


def _run(raw, kb, late_days=0, early_days=0, batch=(), **summary):
    parsed = wr.parse_person(raw)
    precision = wr.column_precision([parsed, *[wr.parse_person(b) for b in batch]])
    return wr.compare_person(parsed, _summary(**summary), late_days, early_days, kb, precision)


def _col(result, key):
    return next(c for c in result.columns if c.key == key)


def test_blank_and_dash_are_empty_and_compare_exactly_against_ours(kb):
    p = wr.parse_person({"account": "a1", "迟到次数": "--", "早退次数": "", "旷工时长": None, "缺卡次数": " ", "事假": "2"})
    assert [p.cells[k].empty for k in ("迟到次数", "早退次数", "旷工时长", "缺卡次数", "事假")] == [True, True, True, True, False]
    assert p.cells["事假"].value == 2
    r = _run({"account": "a1", "外出": "--"}, kb, batch=[{"account": "a2", "外出": "1.5"}], outingMinutes=24)
    assert _col(r, "外出").status == "differ"
    assert _col(_run({"account": "a1", "外出": ""}, kb), "外出").status == "agree"


def test_scheduled_days_leave_out_public_holidays(kb):
    # 系统月报应出勤 29 = 在职排班 22 + 法定假 3 + 不在职 2 + 调班差异 1 + 调休算出勤 1；企微只有在职的实际排班，比的是 22；实际出勤两边都不含
    r = _run({"account": "a1", "应出勤天数": "22", "实际出勤天数": "21"}, kb, scheduledDays=29, actualWorkDays=21, publicHolidayDays=3, creditedLeaveDays=1, notEmployedDays=2, scheduleAdjustmentDays=1, paidRestDays=1)
    assert [(_col(r, k).ours, _col(r, k).status) for k in ("应出勤天数", "实际出勤天数")] == [(22, "agree"), (21, "agree")]


def test_not_compared_columns_counted_not_errors(kb):
    r = _run({"account": "a1", "休息天数": "8", "加班时长": "1", "地点异常": "0", "事假": "0"}, kb)
    assert sorted(r.not_compared_columns) == ["休息天数", "加班时长", "地点异常"]
    assert r.unknown_columns == [] and _col(r, "事假").status == "agree"


def test_display_precision(kb):
    r = _run({"account": "a1", "实际工作时长": "7.5"}, kb, totalWorkMinutes=449)  # 7.4833 小时
    assert _col(r, "实际工作时长").status == "agree"
    r = _run({"account": "a1", "实际出勤天数": "20"}, kb, actualWorkDays=20.4)
    assert _col(r, "实际出勤天数").status == "agree"
    r = _run({"account": "a1", "实际出勤天数": "20"}, kb, actualWorkDays=20.5)
    assert _col(r, "实际出勤天数").status == "differ"


def test_precision_is_per_column_across_the_batch(kb):
    leave = [{"leaveType": "Sick", "minutes": 240, "days": 0.5}]
    r = _run({"account": "a1", "病假": "1"}, kb, batch=[{"account": "a2", "病假": "0.5"}], leaveByType=leave)
    assert _col(r, "病假").status == "differ"
    r = _run({"account": "a1", "病假": "1.0"}, kb, leaveByType=[{"leaveType": "Sick", "minutes": 480, "days": 1.04}])
    assert _col(r, "病假").status == "agree"
    # 整批都是整数也按假期的显示精度比，24.5 天不会被抹成 25
    r = _run({"account": "a1", "病假": "25"}, kb, batch=[{"account": "a2", "病假": "3"}],
             leaveByType=[{"leaveType": "Sick", "minutes": 240, "days": 24.5}])
    assert _col(r, "病假").status == "differ" and _col(r, "病假").ours == 24.5


def test_real_headers_and_unit_suffixes_are_recognised():
    keys = ("应出勤天数 实际出勤天数 休息天数 正常天数 异常天数 标准工作时长 实际工作时长 异常合计 迟到次数 迟到时长 早退次数 早退时长 旷工次数 旷工时长 "
            "缺卡次数 地点异常 设备异常 补卡次数 审批打卡次数 外勤次数 外出 出差 年假 事假 病假 调休假 婚假 产假 陪产假 工伤假 丧假 加班时长 "
            "工作日加班时长 所属规则 职务 工号 部门 姓名").split()
    units = {"应出勤天数": "天", "标准工作时长": "小时", "迟到时长": "分钟"}
    raw = {"account": "a1", **{f"{k}({units[k]})" if k in units else k: "1" for k in keys},
           "1\n星期二": "正常", "2\n星期三": "正常", "31\n星期四": "正常", "5号": "正常"}
    p = wr.parse_person(raw)
    assert p.unknown == []
    assert not {"所属规则", "职务", "工号"} & set(p.not_compared) and "所属规则" not in p.cells
    p = wr.parse_person({"account": "a1", "迟到次数(次)": "1", "标准工作时长（小时）": "168", "5号": "正常", "年终奖": "1"})
    assert "迟到次数" in p.cells and p.not_compared == ["标准工作时长", "5号"] and p.unknown == ["年终奖"]
    p = wr.parse_person({"account": "a1", "年终奖假": "3", "事假": "1"})
    assert p.unknown == ["年终奖假"] and "年终奖假" not in p.cells


def test_day_leave_uses_raw_days(kb):
    leave = [{"leaveType": "Sick", "minutes": 672, "days": 1.4}]
    r = _run({"account": "a1", "病假": "3"}, kb, leaveByType=leave)
    assert _col(r, "病假").status == "differ" and "我们 1.4 天" in _col(r, "病假").line
    assert "没法折算" in _col(_run({"account": "a1", "出差": "2"}, kb), "出差").line
    assert "没法折算" in _col(_run({"account": "a1", "病假": "2"}, kb), "病假").line


def test_day_leave_hours():
    assert wr.day_leave_hours(2, 960, 2) == wr.DayLeave("agree", 16.0, 16.0)
    d = wr.day_leave_hours(3, 960, 2)
    assert d.status == "differ" and d.their_hours == 24.0 and d.our_hours == 16.0
    assert wr.day_leave_hours(2, 0, 0).status == "cannot_convert"
    assert wr.day_leave_hours(0, 0, 0).status == "agree"


def test_late_count_compares_days_not_segments(kb):
    # 四段班一天迟到两段：汇总里按段是 2，按天只有 1
    r = _run({"account": "a1", "迟到次数": "1", "迟到时长": "40"}, kb, late_days=1, lateMinutes=40)
    assert _col(r, "迟到次数").status == "agree" and _col(r, "迟到时长").status == "agree"
    r = _run({"account": "a1", "迟到次数": "2"}, kb, late_days=1, lateMinutes=40)
    assert _col(r, "迟到次数").status == "differ"


def test_manual_excluded_all(kb):
    r = _run({"account": "a1", "实际出勤天数": "1", "事假": "5", "外出": "2"}, kb, settlementMode=1)
    assert r.fully_excluded and r.settlement_mode == "人工核算"
    assert {c.status for c in r.columns} == {"not_compared_settlement"}


def test_presumed_only_leave_columns(kb):
    leave = [{"leaveType": 2, "minutes": 480, "days": 1}]
    r = _run({"account": "a1", "实际出勤天数": "1", "迟到时长": "5", "事假": "2", "外出": "1"}, kb, settlementMode="PresumedPresent", leaveByType=leave)
    assert not r.fully_excluded
    assert _col(r, "实际出勤天数").status == "not_compared_settlement"
    assert _col(r, "迟到时长").status == "not_compared_settlement"
    assert _col(r, "事假").status == "differ" and _col(r, "外出").status == "differ"


def test_known_difference_matched_by_key_and_direction(kb):
    leave = [{"leaveType": 2, "minutes": 480, "days": 1}]
    r = _run({"account": "a1", "事假": "10"}, kb, leaveByType=leave)  # 我们 8 小时 < 企微 10：经共享条目命中 R950
    c = _col(r, "事假")
    assert c.status == "differ" and c.direction == "系统低" and [k["id"] for k in c.known] == ["R950"]
    r = _run({"account": "a1", "事假": "6"}, kb, leaveByType=leave)  # 方向相反：不算已知
    assert _col(r, "事假").known == []
    r = _run({"account": "a1", "迟到时长": "30"}, kb, lateMinutes=10)
    assert "R951" in [k["id"] for k in _col(r, "迟到时长").known]
    r = _run({"account": "a1", "补卡次数": "3"}, kb)
    assert _col(r, "补卡次数").status == "differ" and _col(r, "补卡次数").known == []
