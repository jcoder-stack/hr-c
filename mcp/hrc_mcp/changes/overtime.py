"""加班规则的改动与例子；取整口径同后端 OvertimeCalculator.Round。"""
from ..labels import label
from . import clock

CATEGORIES = ("工作日", "休息日", "法定节假日")


def round_minutes(minutes: int, rule: dict) -> int:
    if rule.get("minimumMinutes") and minutes < rule["minimumMinutes"]:
        return 0
    step = rule.get("roundingMinutes") or 0
    out = minutes
    if step and rule.get("roundingMode") is not None:
        mode = label("rounding_mode", rule["roundingMode"])
        if mode == "向上":
            out = -(-minutes // step) * step
        elif mode == "四舍五入":
            out = (minutes + step // 2) // step * step
        else:
            out = (minutes + (rule.get("roundingToleranceMinutes") or 0)) // step * step
    cap = rule.get("dailyCapMinutes")
    return min(out, cap) if cap is not None else out


def _samples(rule: dict) -> list[int]:
    """只取规则自己会变档的边界：起步、第一个档位、单日上限。"""
    step, minimum, cap = rule.get("roundingMinutes") or 0, rule.get("minimumMinutes") or 0, rule.get("dailyCapMinutes")
    out: set[int] = set()
    if minimum:
        out |= {minimum - 1, minimum}
    if step and rule.get("roundingMode") is not None:
        target = -(-max(minimum, step) // step) * step + step if minimum else step
        mode = label("rounding_mode", rule["roundingMode"])
        edge = target - step + 1 if mode == "向上" else target - step // 2 if mode == "四舍五入" else target - (rule.get("roundingToleranceMinutes") or 0)
        out |= {edge - 1, edge}
    if cap is not None:
        out |= {cap, cap + max(step, 1)}
    return sorted(m for m in out if m > 0)


def _same_numbers(a: dict, b: dict) -> bool:
    keys = ("roundingMinutes", "roundingMode", "dailyCapMinutes", "minimumMinutes", "roundingToleranceMinutes")
    return all((a.get(k) or 0) == (b.get(k) or 0) for k in keys[2:] + keys[:1]) and label("rounding_mode", a.get("roundingMode")) == label("rounding_mode", b.get("roundingMode"))


def _shift_line(shift: dict, rule: dict) -> str:
    name, start = shift.get("name"), shift.get("overtimeStartTime")
    if not start:
        return f"  - {name}：没设加班起算时刻，上这个班的工作日不算加班"
    begin = clock.minutes(start)
    segments = shift.get("segments") or []
    if not segments or begin < clock.minutes(segments[-1]["end"]):
        return f"  - {name}：{clock.at(begin)} 起算，起算在班内或不是固定班，不举例"
    if any(clock.minutes(end) > begin for end in [shift.get("lunchEnd"), *(b["end"] for b in shift.get("restBreaks") or [])] if end):
        return f"  - {name}：{clock.at(begin)} 起算，起算后还有休息，不举例"
    limit = clock.minutes(shift["punchWindowEnd"]) if shift.get("punchWindowEnd") else None
    shown = [f"{clock.at(begin + m)} 下班 → 加班 {round_minutes(m, rule)} 分钟" for m in _samples(rule) if limit is None or begin + m <= limit]
    return f"  - {name}：{clock.at(begin)} 起算" + (f"；{'；'.join(shown)}" if shown else "，下班卡晚多少就记多少分钟")


def render(group: dict, shifts: list[dict]) -> str:
    """加班例子：只从班次起算时刻与组的加班规则推，不带任何默认值。"""
    if not group.get("overtimeEnabled"):
        return "加班：这个组不统计加班，每天都记 0。"
    if group.get("settlementMode") is not None and label("settlement_mode", group["settlementMode"]) != "系统核算":
        return "加班：核算方式不是系统核算，不统计加班。"
    rules = {label("day_kind_category", r.get("category")): r for r in group.get("overtimeRules") or []}
    workday = rules.get("工作日")
    if not workday:
        return ""
    lines = [_shift_line(s, workday) for s in shifts]
    for name in CATEGORIES[1:]:
        rule = rules.get(name)
        if rule is None:
            continue
        if _same_numbers(rule, workday):
            lines.append(f"  - {name}：在岗时间都算加班，取整规则与工作日相同")
        else:
            shown = "；".join(f"在岗 {m} 分钟 → 加班 {round_minutes(m, rule)} 分钟" for m in _samples(rule))
            lines.append(f"  - {name}：在岗时间都算加班{'；' + shown if shown else '，在岗多少就记多少分钟'}")
    return "工作日加班会怎么算（按这次的设置推的例子，以打卡和核算为准；计入月报的加班还要经加班核对，定了的按核对的依据）：\n" + "\n".join(lines)
