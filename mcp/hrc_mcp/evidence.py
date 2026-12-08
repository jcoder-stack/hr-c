"""取证工具共用的纯计算：分位数、倍数、最贴近的班次、与异常相关的已知差异条目。不做 I/O。"""
import re
import statistics

from .knowledge import KnowledgeBase, KnowledgeError, strip_codes

_DAY_MINUTES = 1440

_FLAG_METRIC = {
    "Absent": "AbsentMinutes",
    "Late": "LateMinutes",
    "EarlyLeave": "EarlyLeaveMinutes",
    "MissingCheckIn": "MissingPunchCount",
    "MissingCheckOut": "MissingPunchCount",
}
# 任何异常都要先确认当天是否应出勤、日类型怎么判，这两项与具体标记无关
_ALWAYS_METRICS = ("DayStatus", "ScheduledDays")

# 已修复的代码缺陷只影响修复前算出的数字，分析现在的数据用不上
_FIXED = "已修复"

# 供取证工具的测试共用：输出里出现这些词就是在下结论
_NO_VERDICT_WORDS = ("可能是", "疑似", "建议", "原因是")


def quartiles(values: list[int]) -> dict | None:
    if not values:
        return None
    if len(values) == 1:
        v = values[0]
        return {"median": v, "q1": v, "q3": v, "n": 1}
    q1, median, q3 = statistics.quantiles(values, n=4, method="inclusive")
    return {"median": median, "q1": q1, "q3": q3, "n": len(values)}


def ratio_to_median(value: float, values: list[float]) -> float | None:
    """value 是中位数的几倍。调用方负责先剔除应出勤为 0 的日子，否则占比会被无意义的 0 压低。"""
    if not values:
        return None
    median = statistics.median(values)
    if median == 0:
        return None
    return value / median


def _minutes_of_day(text: str) -> int:
    """HH:mm、HH:mm:ss，或跨零点的 "1.08:00:00"（天数.时:分:秒）；一律折回一天内。"""
    clock = text.rpartition(".")[2] if re.match(r"^\d+\.\d", text) else text
    hours, minutes = clock.split(":")[:2]
    return (int(hours) * 60 + int(minutes)) % _DAY_MINUTES


def _ring_distance(a: int, b: int) -> int:
    d = abs(a - b)
    return min(d, _DAY_MINUTES - d)


def ordered_segments(shift: dict) -> list[dict]:
    """后端不保证班段的返回顺序，首段末段一律按 index 取。"""
    return sorted(shift.get("segments") or [], key=lambda s: s.get("index", 0))


def shift_diff(first_local: str, last_local: str, shift: dict) -> int | None:
    """首卡与首段起点、末卡与末段终点的环上距离之和；班次没有班段时无从比较，返回 None。"""
    segments = ordered_segments(shift)
    if not segments:
        return None
    return (_ring_distance(_minutes_of_day(first_local), _minutes_of_day(segments[0]["start"]))
            + _ring_distance(_minutes_of_day(last_local), _minutes_of_day(segments[-1]["end"])))


def rank_nearest(diffs: list[tuple[str, int]], scheduled: str | None, peer_use: dict[str, int] | None) -> dict | None:
    """diffs 是（班次名, 时刻差），按班次列表顺序。取差最小的；并列时全部列出：所排班次在前，其次同部门用这个班次的人多的在前，
    再按列表顺序。peer_use 没取到为 None，并列项的人数写 null。"""
    if not diffs:
        return None
    best = min(d for _, d in diffs)
    names = list(dict.fromkeys(n for n, d in diffs if d == best))
    order = {n: i for i, n in enumerate(names)}
    names.sort(key=lambda n: (n != scheduled, -(peer_use or {}).get(n, 0), order[n]))
    out: dict = {"shiftName": names[0], "diffMinutes": best}
    if len(names) > 1:
        out["tiedShifts"] = [{"shiftName": n, "sameDepartmentPeople": None if peer_use is None else peer_use.get(n, 0)} for n in names]
    return out


def _id_number(entry: dict) -> int:
    digits = re.sub(r"\D", "", entry["id"])
    return int(digits) if digits else 0


def _dated_inside(kb: KnowledgeBase, entry: dict, date_from: str, date_to: str) -> bool:
    """没有 dates 的条目不限日子，一直适用；有 dates 的，至少一段与周期相交才算相关。"""
    dates = entry.get("dates")
    if not dates:
        return True
    if kb.parse_dates is None:
        raise KnowledgeError("知识库没有装载 dates 解析器，无法按周期筛条目")
    return any(start <= date_to and end >= date_from for start, end in kb.parse_dates(dates))


def related_entries(kb: KnowledgeBase, flags: set[str], date_from: str, date_to: str) -> list[dict]:
    """与异常标记相关、仍然有效的已知差异；只给 HR 判断用得上的字段，依据、例子、注意事项留在知识库里。"""
    metrics = {_FLAG_METRIC[f] for f in flags if f in _FLAG_METRIC} | set(_ALWAYS_METRICS)
    picked = sorted((e for e in kb.entries if e["metric"] in metrics and e["status"] != _FIXED and _dated_inside(kb, e, date_from, date_to)), key=_id_number)
    return [{"id": e["id"], "metric": e["metric"], "category": e["category"], "status": e["status"], "authority": e.get("authority"),
             "direction": e.get("direction"), **{k: strip_codes(str(e.get(k) or "")) for k in ("claim", "ours")}}
            for e in picked]
