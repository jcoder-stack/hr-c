import pytest

from hrc_mcp.evidence import quartiles, rank_nearest, ratio_to_median, related_entries, shift_diff
from hrc_mcp.knowledge import KnowledgeBase

DAY = {"name": "白班", "segments": [{"index": 0, "start": "08:00:00", "end": "17:30:00"}]}
NIGHT = {"name": "夜班", "segments": [{"index": 0, "start": "20:00:00", "end": "1.08:00:00"}]}


def test_quartiles():
    assert quartiles([1, 2, 3, 4, 5]) == {"median": 3, "q1": 2, "q3": 4, "n": 5}
    assert quartiles([7]) == {"median": 7, "q1": 7, "q3": 7, "n": 1}
    assert quartiles([]) is None


def test_median_skips_days_without_scheduled():
    # 调用方只传应出勤不为 0 的日子的占比；中位数为 0 时没有可比的倍数
    assert ratio_to_median(0.45, [0.02, 0.03, 0.45]) == pytest.approx(15)
    assert ratio_to_median(0.45, [0, 0, 0.45]) is None
    assert ratio_to_median(0.45, []) is None


def test_shift_diff_overnight_on_the_ring_and_segments_by_index():
    # 夜班下班在次日，按 24 小时环比较，不按自然日
    assert shift_diff("20:02", "08:05", NIGHT) == 7
    assert shift_diff("20:02", "08:05", DAY) > 7
    # 后端不保证班段按顺序返回，首末段要按 index 取
    split = {"name": "两段", "segments": [{"index": 1, "start": "13:30", "end": "17:30"}, {"index": 0, "start": "08:00", "end": "12:00"}]}
    assert shift_diff("08:00", "17:30", split) == 0


def test_rank_nearest_ties_put_scheduled_then_same_department_shifts_first():
    assert rank_nearest([("白班", 9), ("夜班", 700)], None, None) == {"shiftName": "白班", "diffMinutes": 9}
    assert rank_nearest([], None, None) is None
    diffs = [("白班", 18), ("四段", 18), ("夜班", 641)]
    tied = rank_nearest(diffs, None, {"四段": 36, "夜班": 1})
    assert tied == {"shiftName": "四段", "diffMinutes": 18,
                    "tiedShifts": [{"shiftName": "四段", "sameDepartmentPeople": 36}, {"shiftName": "白班", "sameDepartmentPeople": 0}]}
    assert rank_nearest(diffs, "白班", {"四段": 36})["shiftName"] == "白班"


def _kb(knowledge_dir, extra=()):
    def entry(i, metric, **more):
        return {"id": i, "metric": metric, "category": "B", "status": "生效", "authority": "ours",
                "direction": "系统低", "claim": "c" + i, "ours": "o", "basis": "b", "example": "e", "caveat": "", **more}
    parse_dates = KnowledgeBase.load(knowledge_dir).parse_dates
    return KnowledgeBase(entries=[entry("R10", "AbsentMinutes"), entry("R1", "WorkMinutes"),
                                  entry("R2", "ScheduledDays", dates="2026-06-20"), entry("R3", "DayStatus"),
                                  entry("R31", "AbsentMinutes", dates="2026-09-20"), entry("R45", "AbsentMinutes", dates="2026-09-27"),
                                  *(entry(i, "AbsentMinutes", dates=d) for i, d in extra)],
                         metric_names={}, metrics=set(), shared={}, parse_dates=parse_dates)


def test_related_entries_drop_internal_fields_and_fixed_defects(knowledge_dir):
    kb = _kb(knowledge_dir)
    # 已修复的代码缺陷与分析现在的数据无关，两个取证工具都不给
    kb.entries.append({"id": "R60", "metric": "AbsentMinutes", "category": "C", "status": "已修复", "authority": "wecom",
                       "direction": "系统高", "claim": "c", "ours": "o", "basis": "b", "example": "e", "caveat": ""})
    out = related_entries(kb, {"Absent"}, "2026-06-01", "2026-06-30")
    assert [e["id"] for e in out] == ["R2", "R3", "R10"]
    assert all(set(e) == {"id", "metric", "category", "status", "authority", "direction", "claim", "ours"} for e in out)


def test_related_entries_filter_by_dates_and_range_overlap(knowledge_dir):
    kb = _kb(knowledge_dir, extra=[("R50", "2026-09-28～2026-10-08")])

    def ids(a, b):
        return [e["id"] for e in related_entries(kb, {"Absent"}, a, b)]
    assert ids("2026-09-01", "2026-09-30") == ["R3", "R10", "R31", "R45", "R50"]
    assert "R50" in ids("2026-10-01", "2026-10-31") and "R50" not in ids("2026-08-01", "2026-08-31")
