from datetime import date

from ..config_text import hm
from ..labels import label
from . import overtime
from . import pattern as patterns
from .clock import at as _at, minutes as _minutes


def _band(delta: int, tolerance: int, grace, step, segment: int, word: str) -> str:
    """与后端 SegmentEvaluator.Band 同一判据。"""
    if delta <= tolerance:
        return "正常"
    if grace is None or step is None or delta <= grace:
        return f"{word} {delta} 分钟"
    return f"旷工 {min(-(-delta // step) * step, segment)} 分钟（不记{word}）"


def _deltas(tolerance: int, grace, step) -> list[int]:
    out = [tolerance, tolerance + 1] if tolerance else [1]
    if grace is not None and step is not None and grace > tolerance:
        out += [grace, grace + 1]
    return sorted({d for d in out if d > 0})


def _shift_lines(shift: dict, group: dict) -> list[str]:
    segs = shift.get("segments") or []
    start, end = _minutes(segs[0]["start"]), _minutes(segs[-1]["end"])
    first, last = _minutes(segs[0]["end"]) - start, end - _minutes(segs[-1]["start"])
    late, early = shift.get("lateToleranceMinutes") or 0, shift.get("earlyLeaveToleranceMinutes") or 0
    lg, ls = group.get("lateAbsenceGraceMinutes"), group.get("lateAbsenceStepMinutes")
    eg, es = group.get("earlyLeaveAbsenceGraceMinutes"), group.get("earlyLeaveAbsenceStepMinutes")
    # 班内休息不计迟到早退：封顶按扣完休息的分钟，例子只举到碰上休息之前
    breaks = [(_minutes(b["start"]), _minutes(b["end"])) for b in shift.get("restBreaks") or []]
    first_rests = [b for b in breaks if b[1] < start + first]
    last_rests = [b for b in breaks if b[0] > end - last]
    first_cap, last_cap = first - sum(b - a for a, b in first_rests), last - sum(b - a for a, b in last_rests)
    first = min([first, *(a - start + 1 for a, _ in first_rests)])
    last = min([last, *(end - b + 1 for _, b in last_rests)])
    ins = [f"{_at(start + d)} 到 → {_band(d, late, lg, ls, first_cap, '迟到')}" for d in _deltas(late, lg, ls) if d < first]
    outs = [f"{_at(end - d)} 走 → {_band(d, early, eg, es, last_cap, '早退')}" for d in _deltas(early, eg, es) if d < last]
    more = f"，共 {len(segs)} 段，只举首段上班与末段下班，各段分别判" if len(segs) > 1 else ""
    return [f"  - {shift.get('name')}（{hm(segs[0]['start'])} 上班、{hm(segs[-1]['end'])} 下班{more}）：{'；'.join(ins)}。{'；'.join(outs)}"]


def why_not(group: dict) -> str | None:
    mode = label("settlement_mode", group["settlementMode"]) if group.get("settlementMode") is not None else None
    if mode in ("人工核算", "全勤推定"):
        return f"核算方式是{mode}，不按打卡判迟到早退"
    if group.get("generateIssues") is False:
        return "这个组不生成异常"
    return None


def render(group: dict, shifts: list[dict]) -> str:
    """判罚例子：只从班次容忍与组的折旷工配置推边界，不带任何默认值。"""
    if reason := why_not(group):
        return f"不举迟到早退的例子：{reason}。"
    fixed = [s for s in shifts if label("shift_type", s.get("type")) == "固定班" and s.get("segments")]
    others = [s.get("name") or "" for s in shifts if s not in fixed]
    lines = [line for s in fixed for line in _shift_lines(s, group)]
    note = f"（{'、'.join(others)}不是固定班，不举例）" if others else ""
    if not lines:
        return f"不举迟到早退的例子：{'、'.join(others) or '没有班次'}不是固定班。" if others else ""
    return f"迟到早退会怎么判{note}（按这次的设置推的例子，当天有请假、外出、午休或班内休息时以核算为准）：\n" + "\n".join(lines)


async def shifts_at(api, token, ids: list[str], listed: list[dict], on: date) -> list[dict]:
    """取这些班次在 on 那天在用的一版：列表只给今天的一版，之后另有版本时单独读。"""
    by_id = {s["id"]: s for s in listed}
    out = []
    for i in ids:
        s = by_id.get(i)
        if s is None:
            continue
        later = [v["effectiveFrom"] for v in s.get("versions") or [] if v.get("effectiveFrom") and v["effectiveFrom"] > (s.get("rulesEffectiveFrom") or "")]
        if any(v <= on.isoformat() for v in later):
            s = {**s, **(await api.get_shift_version(token, i, on.isoformat()))}
        out.append(s)
    return out


async def effect(api, token, group: dict, listed: list[dict], start: date, *, show_calendar=True, show_examples=True, show_overtime=True) -> str:
    """HR 看得懂的效果：每天上什么班、迟到早退怎么判。"""
    names = {s["id"]: s.get("name") or s.get("code") for s in listed}
    parts = []
    if show_calendar:
        parts.append(patterns.calendar(group["workPattern"], start, names))
    if show_examples or show_overtime:
        used = await shifts_at(api, token, patterns.referenced(group["workPattern"], group.get("shiftMatch")), listed, start)
        if show_examples:
            parts.append(render(group, used))
        if show_overtime:
            parts.append(overtime.render(group, used))
    return "\n".join(p for p in parts if p)


def start_day(effective_from: str | None, today: str) -> date:
    day = date.fromisoformat(today)
    return max(day, date.fromisoformat(effective_from)) if effective_from else day



def shift_only(shift: dict) -> str:
    """还没有考勤组用的班次：只按班次自己的容忍举例，折旷工与加班取整在考勤组上。"""
    if label("shift_type", shift.get("type")) != "固定班" or not shift.get("segments"):
        return ""
    return "迟到早退会怎么判（只看班次的容忍；折旷工与加班取整看用它的考勤组）：\n" + "\n".join(_shift_lines(shift, {}))


async def shift_effect(api, token, shift: dict, shift_id: str, *, show_examples: bool, show_overtime: bool) -> str:
    """班次改完，用它的考勤组里会怎么判：判罚与加班规则相同的组合成一条。"""
    using = [g for g in await api.list_groups(token) if g.get("isActive") is not False
             and shift_id in patterns.referenced(g.get("workPattern") or {}, g.get("shiftMatch"))]
    if not using:
        return "现在没有在用的考勤组用这个班次。" + ("\n" + shift_only(shift) if show_examples and shift_only(shift) else "")
    by_text: dict[str, list[str]] = {}
    for g in using:
        parts = [render(g, [shift])] if show_examples else []
        if show_overtime:
            parts.append(overtime.render(g, [shift]))
        by_text.setdefault("\n".join(x for x in parts if x), []).append(g.get("name") or "")
    return "\n".join(f"用它的考勤组 {'、'.join(names)}（按各组今天的规则）：\n{text}" for text, names in by_text.items())
