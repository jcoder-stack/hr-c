from datetime import date, timedelta

from ..labels import label, options, parse_label
from . import resolve

WEEKDAYS = {"日": 0, "一": 1, "二": 2, "三": 3, "四": 4, "五": 5, "六": 6}
_WEEKDAY_ALIASES = {**WEEKDAYS, "天": 0}
WEEKDAY_WRITINGS = "写成周几的列表，如 [\"六\", \"日\"]、[\"周六\"]、[\"星期天\"]"
WEEKDAY_NAMES = ("周日", "周一", "周二", "周三", "周四", "周五", "周六")
PATTERN_KEYS = ("pattern", "shift", "rest_days", "alt_rest_days", "anchor_date", "sequence", "rotation_weeks")
REST = "休"
_WEEKLY, _ALTERNATING, _CYCLE, _ROTATION = 0, 1, 2, 3
# 每种模式用哪些项；缺了哪个就点名哪个，不替 HR 猜
_USES = {_WEEKLY: ("shift", "rest_days"), _ALTERNATING: ("shift", "rest_days", "alt_rest_days", "anchor_date"),
         _CYCLE: ("anchor_date", "sequence"), _ROTATION: ("rest_days", "anchor_date", "sequence", "rotation_weeks")}
_DTO = {"shift": "shiftId", "rest_days": "restDays", "alt_rest_days": "altRestDays", "anchor_date": "anchorDate", "sequence": "sequence", "rotation_weeks": "rotationWeeks"}
WORDS = {"pattern": "排班模式", "shift": "上班班次", "rest_days": "休息日", "alt_rest_days": "另一种周的休息日", "anchor_date": "基准日", "sequence": "循环序列 / 轮换顺序",
         "rotation_weeks": "每几周换班"}
# 技术上限：预览太长 HR 看不过来
_MIN_WEEKS, _MAX_WEEKS = 2, 8


def parse_weekdays(value) -> list[int]:
    """认「六 / 周六 / 星期六 / 礼拜六」，周日也可写「日 / 天」；不认识的写法抛 ValueError，由调用方转成拒绝。"""
    days = [value] if isinstance(value, str) else value
    if not isinstance(days, (list, tuple)) or not days:
        raise ValueError(value)
    out = set()
    for d in days:
        if not isinstance(d, str):
            raise ValueError(d)
        key = d.strip()
        for prefix in ("星期", "礼拜", "周"):
            if key.startswith(prefix):
                key = key[len(prefix):]
                break
        if key not in _WEEKDAY_ALIASES:
            raise ValueError(d)
        out.add(_WEEKDAY_ALIASES[key])
    return sorted(out)


def _type(pattern: dict) -> int:
    return parse_label("work_pattern", label("work_pattern", pattern.get("type")))


def _weekdays_of(days) -> list[int]:
    return sorted(WEEKDAYS[_EN[d]] if isinstance(d, str) else d for d in days or [])


_EN = {"Sunday": "日", "Monday": "一", "Tuesday": "二", "Wednesday": "三", "Thursday": "四", "Friday": "五", "Saturday": "六"}


def _monday(d: date) -> date:
    return d - timedelta(days=d.weekday())


def _anchor(value, pattern_type: int) -> str:
    try:
        d = date.fromisoformat(str(value).strip())
    except ValueError:
        raise resolve.ResolveError(f"基准日「{value}」认不出，写成 YYYY-MM-DD，如 2026-12-07。") from None
    if pattern_type in (_ALTERNATING, _ROTATION) and d.weekday() != 0:
        m = _monday(d)
        raise resolve.ResolveError(f"基准日要是周一，{d} 是{WEEKDAY_NAMES[(d.weekday() + 1) % 7]}；它所在那周的周一是 {m}，请 HR 确认从哪一周起算。")
    return d.isoformat()


async def _parse(api, token, key: str, value, pattern_type: int):
    if key == "shift":
        return (await resolve.shift(api, token, str(value)))["id"]
    if key in ("rest_days", "alt_rest_days"):
        if value == []:
            return []
        try:
            return parse_weekdays(value)
        except ValueError:
            raise resolve.ResolveError(f"{WORDS[key]}「{value}」不认识，{WEEKDAY_WRITINGS}；一天都不休写 []。") from None
    if key == "anchor_date":
        return _anchor(value, pattern_type)
    if key == "sequence":
        if not isinstance(value, list) or not value:
            raise resolve.ResolveError("循环序列 / 轮换顺序要写成班次名的列表。")
        if pattern_type == _ROTATION and REST in value:
            raise resolve.ResolveError("轮换的顺序里只写班次，不写「休」；哪几天休用休息日（rest_days）给。")
        return [None if v == REST else (await resolve.shift(api, token, str(v)))["id"] for v in value]
    if isinstance(value, bool) or not isinstance(value, int):
        raise resolve.ResolveError(f"每几周换班「{value}」要写整数。")
    return value


async def build(api, token, base: dict | None, p: dict) -> dict:
    """按 HR 给的项拼出排班模式。有底版时，新模式也用的项沿用底版，其余一律要 HR 给；新模式不用的项清空。"""
    if "pattern" in p:
        try:
            kind = parse_label("work_pattern", p["pattern"])
        except KeyError:
            raise resolve.ResolveError(f"排班模式「{p['pattern']}」不认识，可选：{' / '.join(options('work_pattern'))}。") from None
    else:
        kind = _type(base)
    name, uses = label("work_pattern", kind), _USES[kind]
    extra = [WORDS[k] for k in _DTO if k in p and p[k] is not None and k not in uses]
    if extra:
        raise resolve.ResolveError(f"「{name}」用不到：{'、'.join(extra)}。要换模式就把 pattern 一起给。")
    # 循环与轮换的序列含义不同（逐日 / 逐周），换模式时不沿用
    same = base is not None and _type(base) == kind
    out = {"type": kind, "shiftId": None, "restDays": [], "altRestDays": [], "sequence": [], "anchorDate": None, "rotationWeeks": None}
    missing = []
    for key in uses:
        dto = _DTO[key]
        if p.get(key) is not None:
            out[dto] = await _parse(api, token, key, p[key], kind)
            continue
        old = base.get(dto) if base else None
        carried = base is not None and key in _USES[_type(base)] and key not in ("sequence", "anchor_date") and old is not None
        if same or carried:
            out[dto] = _weekdays_of(old) if key in ("rest_days", "alt_rest_days") else old
        else:
            missing.append(f"{WORDS[key]}（{key}）")
    if missing:
        raise resolve.ResolveError(f"「{name}」考勤组要给：{'、'.join(missing)}")
    return out


def shift_on(pattern: dict, day: date) -> str | None:
    """这一天按排班模式上哪个班（班次 id），休息为 None；与后端 WorkPattern.ShiftIdOn 同一算法，不含节假日与按分配覆盖的基准日。"""
    kind = _type(pattern)
    dow = (day.weekday() + 1) % 7
    rest = _weekdays_of(pattern.get("restDays"))
    if kind == _WEEKLY:
        return None if dow in rest else pattern.get("shiftId")
    anchor = date.fromisoformat(pattern["anchorDate"][:10])
    if kind == _CYCLE:
        seq = pattern["sequence"]
        return seq[(day - anchor).days % len(seq)]
    weeks = (_monday(day) - _monday(anchor)).days // 7
    if kind == _ALTERNATING:
        days = rest if weeks % 2 == 0 else _weekdays_of(pattern.get("altRestDays"))
        return None if dow in days else pattern.get("shiftId")
    seq = pattern["sequence"]
    return None if dow in rest else seq[(weeks // pattern["rotationWeeks"]) % len(seq)]


def _weeks_needed(pattern: dict) -> int:
    kind = _type(pattern)
    if kind == _ROTATION:
        return pattern["rotationWeeks"] + 1
    if kind == _CYCLE:
        return -(-len(pattern["sequence"]) // 7) + 1
    return _MIN_WEEKS


def calendar(pattern: dict, start: date, names: dict[str, str]) -> str:
    """从 start 起按周列每天上什么班；相邻同班的日子并成一段。"""
    if not (pattern.get("shiftId") or any(pattern.get("sequence") or [])) or (_type(pattern) != _WEEKLY and not pattern.get("anchorDate")):
        return ""
    need = _weeks_needed(pattern)
    weeks = min(max(_MIN_WEEKS, need), _MAX_WEEKS)
    lines, monday = [], _monday(start)
    for w in range(weeks):
        runs: list[list] = []
        for i in range(7):
            d = monday + timedelta(days=w * 7 + i)
            if d < start:
                continue
            sid = shift_on(pattern, d)
            text = REST if sid is None else names.get(sid) or "未知班次"
            if runs and runs[-1][2] == text:
                runs[-1][1] = d
            else:
                runs.append([d, d, text])
        wk = lambda d: WEEKDAY_NAMES[(d.weekday() + 1) % 7]
        parts = [f"{wk(a)} {t}" if a == b else f"{wk(a)}至{wk(b)} {t}" for a, b, t in runs]
        first = max(monday + timedelta(days=w * 7), start)
        lines.append(f"  - {first} 起这周：{'，'.join(parts)}")
    tail = f"（只列 {weeks} 周，没列到一轮结束）" if need > _MAX_WEEKS else ""
    return f"从 {start} 起每天上什么班{tail}（只按排班模式展开，没算节假日调休，也没算个人分配另设的基准日）：\n" + "\n".join(lines)


def describe(pattern: dict, key: str, names: dict[str, str]) -> str:
    """排班模式里一项的人话。"""
    if key == "pattern":
        return label("work_pattern", pattern.get("type"))
    v = pattern.get(_DTO[key])
    if key == "shift":
        return names.get(v) or "未设"
    if key in ("rest_days", "alt_rest_days"):
        return "、".join(WEEKDAY_NAMES[d] for d in _weekdays_of(v)) or "无"
    if key == "sequence":
        return "、".join(REST if i is None else names.get(i) or "未知班次" for i in v or []) or "未设"
    return str(v) if v is not None else "未设"


def lines(pattern: dict, names: dict[str, str]) -> list[str]:
    return [f"{WORDS[k]} {describe(pattern, k, names)}" for k in ("pattern", *_USES[_type(pattern)])]


def same(a: dict, b: dict, key: str) -> bool:
    if key == "pattern":
        return _type(a) == _type(b)
    x, y = a.get(_DTO[key]), b.get(_DTO[key])
    if key in ("rest_days", "alt_rest_days"):
        return _weekdays_of(x) == _weekdays_of(y)
    return (x or None) == (y or None)


def referenced(pattern: dict, match: dict | None) -> list[str]:
    ids = [pattern.get("shiftId"), *(pattern.get("sequence") or []), *(c.get("shiftId") for c in (match or {}).get("candidates") or [])]
    return list(dict.fromkeys(i for i in ids if i))
