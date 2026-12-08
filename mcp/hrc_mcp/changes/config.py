import re
from datetime import date

from ..config_text import hm
from ..labels import label as label_of, parse_label
from ..tools.describe.common import today
from . import ChangeKind, PreviewResult, examples, register, resolve, shift_check
from . import pattern as patterns
from .clock import minutes
from .render import render_config_impact

# 可写字段集合，与 CreateUpdateAttendanceGroupDto / CreateUpdateShiftDto 对齐，不带审计字段与版本字段。
# 请求体整份替换底版：漏掉一个字段，后端就把它当成「没有」存下去（漏了 shiftMatch 就等于关掉按打卡匹配）
GROUP_FIELDS = ("code", "name", "workPattern", "holidayCalendarCode", "monthlyOvertimeCapMinutes", "makeupDeadlineHours", "generateIssues", "settlementMode",
                "lateAbsenceGraceMinutes", "lateAbsenceStepMinutes", "earlyLeaveAbsenceGraceMinutes", "earlyLeaveAbsenceStepMinutes", "overtimeEnabled", "overtimeRules",
                "shiftMatch")
# 颜色只在给值时才改，不带
SHIFT_FIELDS = ("code", "name", "type", "lateToleranceMinutes", "earlyLeaveToleranceMinutes", "segments", "requiredPunchCount", "flexInStart", "flexInEnd", "workDurationMinutes",
                "lunchStart", "lunchEnd", "restBreaks", "overtimeStartTime", "punchWindowStart", "punchWindowEnd")

GROUP_MAP = {"name": "name", "holiday_calendar_code": "holidayCalendarCode", "makeup_deadline_hours": "makeupDeadlineHours", "late_absence_grace_minutes": "lateAbsenceGraceMinutes",
             "late_absence_step_minutes": "lateAbsenceStepMinutes", "early_leave_absence_grace_minutes": "earlyLeaveAbsenceGraceMinutes", "early_leave_absence_step_minutes": "earlyLeaveAbsenceStepMinutes",
             "generate_issues": "generateIssues", "overtime_enabled": "overtimeEnabled"}
SHIFT_MAP = {"name": "name", "late_tolerance_minutes": "lateToleranceMinutes", "early_leave_tolerance_minutes": "earlyLeaveToleranceMinutes",
             "flex_in_start": "flexInStart", "flex_in_end": "flexInEnd", "work_duration_minutes": "workDurationMinutes",
             "lunch_start": "lunchStart", "lunch_end": "lunchEnd", "punch_window_start": "punchWindowStart", "punch_window_end": "punchWindowEnd",
             "overtime_start_time": "overtimeStartTime", "required_punch_count": "requiredPunchCount"}
SETTLEMENT_OPTIONS = "系统核算 / 全勤推定 / 人工核算"

# 字段中文名取界面叫法（【考勤组】【班次】页）
GROUP_LABELS = {"name": "名称", "holiday_calendar_code": "节假日日历", "makeup_deadline_hours": "补卡截止（小时）", "late_absence_grace_minutes": "迟到按旷工宽限（分钟）",
                "late_absence_step_minutes": "迟到按旷工步长（分钟）", "early_leave_absence_grace_minutes": "早退按旷工宽限（分钟）",
                "early_leave_absence_step_minutes": "早退按旷工步长（分钟）", "generate_issues": "生成异常", "settlement_mode": "核算方式",
                "pattern": "排班模式", "shift": "上班班次", "rest_days": "休息日", "alt_rest_days": "另一种周的休息日", "anchor_date": "基准日",
                "sequence": "循环序列 / 轮换顺序", "rotation_weeks": "每几周换班", "shift_match": "按打卡匹配班次", "overtime_enabled": "统计加班",
                "overtime_rules": "加班规则", "overtime_changes": "加班规则"}
SHIFT_LABELS = {"name": "名称", "late_tolerance_minutes": "迟到容忍（分钟）", "early_leave_tolerance_minutes": "早退容忍（分钟）", "flex_in_start": "弹性上班起",
                "flex_in_end": "弹性上班止", "work_duration_minutes": "净工作时长（分钟）", "lunch_start": "午休开始", "lunch_end": "午休结束", "rest_breaks": "班内休息",
                "punch_window_start": "最早可打卡时间", "punch_window_end": "最晚可打卡时间", "segments": "打卡段", "overtime_start_time": "加班起算时刻", "required_punch_count": "打卡次数"}
_LADDER_KEYS = ("late_absence_grace_minutes", "late_absence_step_minutes", "early_leave_absence_grace_minutes", "early_leave_absence_step_minutes")
UNSET = "未设 / 不限"
UNSET_BY_KEY = {"holiday_calendar_code": "使用当年默认日历"}
OTHER_SETTINGS = "其余设置（改班次类型、编码等）只能在 HR.C【{page}】页改。"
# 时刻写法：HH:mm，跨零点写「次日HH:mm」
_CLOCK = re.compile(r"^\s*(次日)?\s*([01]?\d|2[0-3])[:：]([0-5]\d)(?::00)?\s*$")
_DATE = re.compile(r"^\d{4}-\d{2}-\d{2}$")
# 「从一开始」的那一版没有生效日；取它要给一个比任何生效日都早的日子
EARLIEST = "0001-01-01"
OVERTIME_KEYS = {"category": "day_kind_category", "compensation": "overtime_compensation", "rounding_mode": "rounding_mode"}
OVERTIME_NUMBERS = ("multiplier", "rounding_minutes", "daily_cap_minutes", "minimum_minutes", "rounding_tolerance_minutes")


def _refuse(text: str, basis: str = "", next_step: str = "") -> PreviewResult:
    return PreviewResult(text, {"refused": True}, {}, blocked=True, block_reason="refused", refuse_basis=basis, refuse_next=next_step)


def _check_keys(changes, labels: dict, page: str) -> PreviewResult | None:
    if not isinstance(changes, dict) or not changes:
        return _refuse("没说要改哪一项。可改的项：" + "、".join(labels.values()) + "。" + OTHER_SETTINGS.format(page=page),
                       "预览需要知道改哪一项、改成什么。", "说清要改哪一项和改成什么再来。")
    unknown = [k for k in changes if k not in labels]
    if unknown:
        return _refuse(f"不认识这些字段：{'、'.join(map(str, unknown))}，整个改动都不会提交。支持改的字段：" + "、".join(f"{v}（{k}）" for k, v in labels.items()) + "。" + OTHER_SETTINGS.format(page=page))
    return None


def _parse_mode(value) -> int | None:
    try:
        return parse_label("settlement_mode", value) if isinstance(value, str) else None
    except KeyError:
        return None

_TIMESPAN = re.compile(r"(\d+\.)?\d{2}:\d{2}:\d{2}")
SHIFT_TIME_KEYS = ("flex_in_start", "flex_in_end", "lunch_start", "lunch_end", "punch_window_start", "punch_window_end", "overtime_start_time")
CLOCK_WRITINGS = "写成 HH:mm，跨零点写「次日HH:mm」，如 18:00、次日04:30"


def parse_clock(value) -> str | None:
    """HH:mm / 次日HH:mm 转成后端的 TimeSpan 字符串；已是 TimeSpan 写法的原样返回；认不出抛 ValueError。"""
    if isinstance(value, str):
        if _TIMESPAN.fullmatch(value.strip()):
            return value.strip()
        if m := _CLOCK.match(value):
            clock = f"{int(m.group(2)):02d}:{m.group(3)}:00"
            return f"1.{clock}" if m.group(1) else clock
    raise ValueError(value)


def _hhmm(v):
    return hm(v) if isinstance(v, str) and _TIMESPAN.fullmatch(v) else v


def _show(key: str, v) -> str:
    if v is None:
        return UNSET_BY_KEY.get(key, UNSET)
    if isinstance(v, bool):
        return "开" if v else "关"
    return str(_hhmm(v))


def _seg_text(segments) -> str:
    return "、".join(f"{_hhmm(g['start'])}~{_hhmm(g['end'])}" for g in segments or []) or "无"


def _calendar_code(calendars: list[dict], key: str) -> str:
    """考勤组只存日历编码、跨年生效（各年按编码取当年的日历），所以在所有年份的启用日历里找：先按编码，再按名称；
    一个名称对上几种编码时不替 HR 挑。"""
    active = [c for c in calendars if c.get("isActive") is not False]
    if any(c.get("code") == key for c in active):
        return key
    codes = sorted({c.get("code") for c in active if c.get("name") == key})
    if len(codes) == 1:
        return codes[0]
    if codes:
        raise resolve.ResolveError(f"名称为「{key}」的日历对应 {len(codes)} 种编码：" + "、".join(f"{key}（{c}）" for c in codes) + "，请用编码")
    listed = "、".join(dict.fromkeys(f"{c.get('name')}（{c.get('code')}）" for c in sorted(active, key=lambda c: (c.get("code") or "", c.get("year") or 0))))
    raise resolve.ResolveError(f"没有名称或编码为「{key}」的启用日历；现有：{listed or '（一本也没有）'}")


def _calendar_names(calendars: list[dict]) -> dict[str, str]:
    """编码 → 显示用的名称：同一编码各年名称不同时取今年的，今年没有就取最近一年的。"""
    this_year = date.today().year
    return {c.get("code"): c.get("name") for c in sorted(calendars, key=lambda c: (c.get("year") == this_year, c.get("year") or 0)) if c.get("name")}


def _value(key: str, v, calendars: dict[str, str]) -> str:
    if key == "holiday_calendar_code" and v is not None:
        return f"{calendars[v]}（{v}）" if v in calendars else str(v)
    return _show(key, v)


# ---------- 版本：先定改哪一版 ----------

def version_label(v: dict) -> str:
    frm = v.get("effectiveFrom")
    return f"{frm} 起「{v.get('name')}」" if frm else f"从一开始「{v.get('name')}」"


def _versions_text(versions: list[dict]) -> str:
    return "；".join(version_label(v) for v in versions)


def _next_start(versions: list[dict], start: str | None) -> str | None:
    later = sorted(v["effectiveFrom"] for v in versions if v.get("effectiveFrom") and (start is None or v["effectiveFrom"] > start))
    return later[0] if later else None


async def pick_version(current: dict, p: dict, noun: str, get_version) -> tuple[dict, dict] | PreviewResult:
    """返回（底版，版本说明）。底版是这次改动要改在其上的那一版：给了生效日取那天在用的一版，否则只有一版时取它；
    已分版本又没说改哪一版就拒绝——生效日由 HR 定，不替 HR 选今天或下月 1 日。"""
    eff, undated = p.get("effective_from"), p.get("undated_version") is True
    versions = current.get("versions") or []
    starts = [v.get("effectiveFrom") for v in versions]
    listed = f"现有 {len(versions)} 版：{_versions_text(versions)}。" if versions else ""
    if eff is not None:
        if not isinstance(eff, str) or not _DATE.fullmatch(eff.strip()):
            return _refuse(f"生效日「{eff}」认不出，写成 YYYY-MM-DD，如 2026-12-01。", "生效日决定改哪一版。", "问清 HR 新规则从哪天开始再预览。")
        eff = eff.strip()
        base = current if current.get("rulesEffectiveFrom") == eff else await get_version(eff)
        nxt = _next_start(versions, eff)
        until = f"，管到 {nxt} 前一天" if nxt else ""
        scope = (f"修正 {eff} 起的那一版：这一版管的日子都按改后的规则算{until}" if eff in starts
                 else f"新增一版：{eff} 之前仍按原来的规则算，从 {eff} 起按改后的规则算{until}")
        return base, {"effectiveFrom": eff, "undatedVersion": False, "scope": scope}
    if undated:
        if None not in starts:
            return _refuse(f"{noun}没有「从一开始」的那一版，各版都有生效日。{listed}", "要改的那一版不存在。", "说清要改哪一版：effective_from 写那一版的生效日。")
        base = current if len(versions) <= 1 else await get_version(EARLIEST)
        nxt = _next_start(versions, None)
        scope = "修正从一开始的那一版：" + (f"它管的日子（到 {nxt} 前一天）都按改后的规则算" if nxt else "全部日子都按改后的规则算")
        return base, {"effectiveFrom": None, "undatedVersion": True, "scope": scope}
    if len(versions) <= 1 and None in (starts or [None]):
        return current, {"effectiveFrom": None, "undatedVersion": False, "scope": "修正唯一的一版：全部日子（含已核算的历史）都按改后的规则算；只想从某天起改，就给 effective_from"}
    return _refuse(f"{noun}的规则按生效日分版本，没说改哪一版。{listed}",
                   "规则有生效日时不给生效日，就不知道改哪一版。",
                   "问 HR 新规则从哪天开始，用 effective_from（YYYY-MM-DD）再预览：等于某版的生效日就是修正那一版，否则从那天起新增一版；"
                   "要改从一开始的那一版就给 undated_version: true。生效日由 HR 定，不要替 HR 选。")


def _with_version(body: dict, version: dict) -> dict:
    body["effectiveFrom"] = version["effectiveFrom"]
    body["undatedVersion"] = version["undatedVersion"]
    return body


# ---------- 按打卡匹配班次 ----------

def _match_text(match: dict | None, names: dict[str, str]) -> str:
    candidates = (match or {}).get("candidates") or []
    if not candidates:
        return "关（不按打卡匹配）"
    return "、".join(f"{names.get(c.get('shiftId'), '未知班次')} {hm(c.get('windowStart'))}–{hm(c.get('windowEnd'))}" for c in candidates)


def _match_key(match: dict | None) -> list[tuple]:
    return sorted((c.get("shiftId"), hm(c.get("windowStart")), hm(c.get("windowEnd"))) for c in (match or {}).get("candidates") or [])


async def _parse_match(api, token, value) -> dict | None | PreviewResult:
    """null 关闭；否则每个候选写 {shift, start, end}。时段由 HR 给，这里不补任何数值；后端再校验重叠、跨度与班次类型。"""
    if value is None:
        return None
    if not isinstance(value, list) or len(value) < 2 or not all(isinstance(c, dict) for c in value):
        return _refuse("按打卡匹配班次要写成候选列表，至少两个：[{shift: 班次名, start: 起, end: 止}, …]；关掉写 null。时刻" + CLOCK_WRITINGS + "。",
                       "匹配时段由 HR 定，至少两个候选才谈得上匹配。", "问清 HR 每个班次的匹配时段再预览。")
    out = []
    for c in value:
        if not {"shift", "start", "end"} <= set(c):
            return _refuse(f"候选「{c}」缺 shift / start / end。", "每个候选都要有班次与时段起止。", "补全后再预览。")
        shift = await resolve.shift(api, token, str(c["shift"]))
        try:
            start, end = parse_clock(c["start"]), parse_clock(c["end"])
        except ValueError:
            return _refuse(f"候选「{c['shift']}」的时段「{c['start']}–{c['end']}」认不出，{CLOCK_WRITINGS}。", "时段写法不对。", "改好写法再预览。")
        out.append({"shiftId": shift["id"], "windowStart": start, "windowEnd": end})
    return {"candidates": out}


# ---------- 加班规则 ----------

def _overtime_rule(raw) -> dict:
    """HR 的写法换成后端的 OvertimeRuleDto；不给的项不补值（取整步长不给即不取整，这是「没有这条规则」的状态）。"""
    if not isinstance(raw, dict):
        raise ValueError(f"「{raw}」不是一条规则")
    unknown = [k for k in raw if k not in OVERTIME_KEYS and k not in OVERTIME_NUMBERS]
    if unknown:
        raise ValueError(f"不认识的项：{'、'.join(unknown)}")
    rule = {}
    for key, table in OVERTIME_KEYS.items():
        v = raw.get(key)
        if v is None:
            if key != "rounding_mode":
                raise ValueError(f"缺 {key}")
            rule["roundingMode"] = None
            continue
        try:
            rule[{"category": "category", "compensation": "compensation", "rounding_mode": "roundingMode"}[key]] = parse_label(table, str(v))
        except KeyError:
            from ..labels import options
            raise ValueError(f"{key}「{v}」不认识，可选：{' / '.join(options(table))}")
    for key in OVERTIME_NUMBERS:
        v = raw.get(key)
        if v is not None and (isinstance(v, bool) or not isinstance(v, (int, float))):
            raise ValueError(f"{key}「{v}」要写数字")
    rule.update({"multiplier": raw.get("multiplier"), "roundingMinutes": raw.get("rounding_minutes") or 0,
                 "dailyCapMinutes": raw.get("daily_cap_minutes"), "minimumMinutes": raw.get("minimum_minutes"),
                 "roundingToleranceMinutes": raw.get("rounding_tolerance_minutes")})
    return rule


def parse_overtime_rules(value) -> list[dict]:
    if value is None:
        return []
    if not isinstance(value, list):
        raise ValueError("要写成规则列表，清空写 []")
    return [_overtime_rule(r) for r in value]


def merge_overtime(base: list[dict], value) -> list[dict]:
    """只改加班规则里的几项：每条写 category 与要改的项，其余沿用底版。"""
    if not base:
        raise ValueError("这一版还没有加班规则，要用 overtime_rules 把三类日子都配上")
    if not isinstance(value, list) or not value or not all(isinstance(v, dict) for v in value):
        raise ValueError("要写成列表，每条写 category（工作日 / 休息日 / 法定节假日 / 全部）和要改的项")
    out = [dict(r) for r in base]
    for raw in value:
        wanted = raw.get("category")
        hit = [r for r in out if wanted == "全部" or label_of("day_kind_category", r.get("category")) == wanted]
        if not hit:
            raise ValueError(f"category「{wanted}」不认识，可选：工作日 / 休息日 / 法定节假日 / 全部")
        if len(raw) < 2:
            raise ValueError(f"{wanted}没说要改哪一项")
        for r in hit:
            full = {"category": label_of("day_kind_category", r["category"]), "compensation": label_of("overtime_compensation", r["compensation"]), "multiplier": r["multiplier"],
                    "rounding_minutes": r.get("roundingMinutes"), "rounding_mode": label_of("rounding_mode", r["roundingMode"]) if r.get("roundingMode") is not None else None,
                    "daily_cap_minutes": r.get("dailyCapMinutes"), "minimum_minutes": r.get("minimumMinutes"), "rounding_tolerance_minutes": r.get("roundingToleranceMinutes")}
            r.update(_overtime_rule({**full, **{k: v for k, v in raw.items() if k != "category"}}))
    return out


def check_overtime_numbers(rules: list[dict]) -> None:
    """口径同后端 OvertimeRule。"""
    for r in rules:
        name = label_of("day_kind_category", r["category"])
        step, tolerance = r.get("roundingMinutes") or 0, r.get("roundingToleranceMinutes")
        mode = label_of("rounding_mode", r["roundingMode"]) if r.get("roundingMode") is not None else None
        if not r.get("multiplier") or r["multiplier"] <= 0:
            raise ValueError(f"{name}的倍率要大于 0")
        if not 0 <= step <= 240:
            raise ValueError(f"{name}的取整步长要在 0 到 240 分钟")
        if step and mode is None:
            raise ValueError(f"{name}有取整步长就要说取整方式（向上 / 四舍五入 / 向下）")
        if r.get("dailyCapMinutes") is not None and r["dailyCapMinutes"] <= 0:
            raise ValueError(f"{name}的单日上限要大于 0，不设写 null")
        if r.get("minimumMinutes") is not None and not 0 < r["minimumMinutes"] <= 1440:
            raise ValueError(f"{name}的起步要在 1 到 1440 分钟，不设写 null")
        if tolerance is not None and (mode != "向下" or not 0 < tolerance < step):
            raise ValueError(f"{name}的取整容忍只配合向下取整，且要大于 0、小于取整步长，不设写 null")


def overtime_problem(body: dict, shifts: list[dict]) -> PreviewResult | None:
    """开统计加班：三类规则要配齐，排班用到的班次都要有起算时刻（后端也会拒，这里先说成人话）。"""
    rules = body.get("overtimeRules") or []
    try:
        check_overtime_numbers(rules)
    except ValueError as err:
        return _refuse(f"加班规则不合格：{err}。", "加班规则的取值由 HR 定，这里不补。", "按 HR 给的改好再预览。")
    if not body.get("overtimeEnabled"):
        return None
    if len(rules) != 3:
        return _refuse("要统计加班，得先有加班规则：工作日、休息日、法定节假日三类都要配。", "没有规则就不知道加班怎么取整。", "问清 HR 三类日子的规则（overtime_rules），和打开统计加班一起预览。")
    by_id = {s["id"]: s for s in shifts}
    missing = [by_id[i].get("name") for i in patterns.referenced(body.get("workPattern") or {}, None)
               if i in by_id and not by_id[i].get("overtimeStartTime") and len(by_id[i].get("versions") or []) <= 1]
    if missing:
        return _refuse(f"统计加班要求排班用到的班次都有加班起算时刻，还没设的：{'、'.join(missing)}。", "没有起算时刻就不知道从几点开始算加班。",
                       "问 HR 从几点起算，先用 shift_update 设上 overtime_start_time，再来改考勤组。")
    return None


def check_overtime_categories(rules: list[dict]) -> None:
    """三类日子要么都配要么都不配：新建没有后端预览，不先挡就要等 HR 同意之后才被拒。"""
    if rules and sorted(r["category"] for r in rules) != [0, 1, 2]:
        raise ValueError("工作日、休息日、法定节假日要各给一条，或者都不给")


def _norm_rule(r: dict) -> tuple:
    mult = r.get("multiplier")
    return (label_of("day_kind_category", r.get("category")), label_of("overtime_compensation", r.get("compensation")), float(mult) if mult is not None else None,
            r.get("roundingMinutes") or 0, label_of("rounding_mode", r.get("roundingMode")) if r.get("roundingMinutes") else None,
            r.get("dailyCapMinutes"), r.get("minimumMinutes"), r.get("roundingToleranceMinutes"))


def _rules_text(rules: list[dict]) -> str:
    from ..tools.describe.groups import _overtime_row, _overtime_text
    return "；".join(_overtime_text(_overtime_row(r)) for r in sorted(rules, key=_norm_rule)) or "没有加班规则"


_RULE_ITEMS = (("compensation", "补偿方式"), ("multiplier", "倍率"), ("minimumMinutes", "起步"), ("roundingMinutes", "取整步长"), ("roundingMode", "取整方式"),
               ("roundingToleranceMinutes", "取整容忍"), ("dailyCapMinutes", "单日上限"))


def _rules_diff(old: list[dict], new: list[dict]) -> tuple[str, str]:
    """两边都配齐时只说变了的项，三类日子变得一样就合成一条；一边没有规则时整段说。"""
    from ..tools.describe.groups import _overtime_row
    a, b = ({r["category"]: r for r in map(_overtime_row, rules)} for rules in (old, new))
    if set(a) != set(b) or not a:
        return _rules_text(old), _rules_text(new)
    by_change: dict[tuple[str, str], list[str]] = {}
    for cat in ("工作日", "休息日", "法定节假日"):
        if cat not in a:
            continue
        pair = tuple("、".join(f"{word} {'未设' if side[cat].get(k) in (None, 0) else format(side[cat][k], 'g') if isinstance(side[cat][k], (int, float)) else side[cat][k]}"
                               f"{' 分钟' if k.endswith('Minutes') and side[cat].get(k) else ''}"
                               for k, word in _RULE_ITEMS if a[cat].get(k) != b[cat].get(k)) for side in (a, b))
        if pair[0]:
            by_change.setdefault(pair, []).append(cat)
    texts = [("、".join(cats) if len(cats) < 3 else "三类日子都是", pair) for pair, cats in by_change.items()]
    return tuple("；".join(f"{who} {pair[i]}" for who, pair in texts) for i in (0, 1))


# ---------- 考勤组 ----------

def _check_group_values(changes: dict) -> PreviewResult | None:
    mode = changes.get("settlement_mode")
    if "settlement_mode" in changes and _parse_mode(mode) is None:
        return _refuse(f"核算方式「{mode}」不认识，可选：{SETTLEMENT_OPTIONS}。")
    if "overtime_rules" in changes:
        try:
            parsed = parse_overtime_rules(changes["overtime_rules"])
            check_overtime_categories(parsed)
            check_overtime_numbers(parsed)
        except ValueError as err:
            return _refuse(f"加班规则写法不对：{err}。每条写 {{category: 工作日 / 休息日 / 法定节假日, compensation, multiplier, rounding_minutes?, rounding_mode?, daily_cap_minutes?, minimum_minutes?, rounding_tolerance_minutes?（只配合向下取整，小于取整步长）}}，整组替换，清空写 []。",
                           "加班规则的取值由 HR 定，这里不补。", "按 HR 给的规则改好写法再预览。")
    for key in ("overtime_enabled", "generate_issues"):
        if key in changes and not isinstance(changes[key], bool):
            return _refuse(f"{GROUP_LABELS[key]}要写 true / false，收到「{changes[key]}」。")
    return None


def _group_changes(base: dict, new: dict, shifts: list[dict], calendars: dict[str, str]) -> list[dict]:
    """在同一种表示上比较：休息日比数字列表、班次比 id、核算方式比中文名、匹配比（班次, 起, 止）、加班规则比归一后的元组；相同的不算变化。"""
    out = []
    pattern = base.get("workPattern") or {}
    names = {s["id"]: s.get("name") or s.get("code") for s in shifts}
    if target := new.get("workPattern"):
        out += [(key, GROUP_LABELS[key], patterns.describe(pattern, key, names), patterns.describe(target, key, names))
                for key in patterns.PATTERN_KEYS if not patterns.same(pattern, target, key)]
    for key, value in new.items():
        if key in patterns.PATTERN_KEYS or key == "workPattern":
            continue
        label = GROUP_LABELS[key]
        if key == "settlement_mode":
            old_label, new_label = label_of("settlement_mode", base.get("settlementMode")), label_of("settlement_mode", _parse_mode(value))
            if old_label != new_label:
                out.append((key, label, old_label, new_label))
        elif key == "shift_match":
            if _match_key(base.get("shiftMatch")) != _match_key(value):
                out.append((key, label, _match_text(base.get("shiftMatch"), names), _match_text(value, names)))
        elif key == "overtime_rules":
            old_rules = base.get("overtimeRules") or []
            if sorted(map(_norm_rule, old_rules)) != sorted(map(_norm_rule, value)):
                out.append((key, label, *_rules_diff(old_rules, value)))
        else:
            old = base.get(GROUP_MAP[key])
            if old != value:
                out.append((key, label, _value(key, old, calendars), _value(key, value, calendars)))
    return [{"field": k, "label": lb, "from": f, "to": t} for k, lb, f, t in out]


def _group_current(base: dict, new: dict, shifts: list[dict], calendars: dict[str, str]) -> list[tuple[str, str]]:
    pattern = base.get("workPattern") or {}
    names = {s["id"]: s.get("name") or s.get("code") for s in shifts}
    out = []
    for key in new:
        if key == "workPattern":
            continue
        if key in patterns.PATTERN_KEYS:
            value = patterns.describe(pattern, key, names)
        elif key == "settlement_mode":
            value = label_of("settlement_mode", base.get("settlementMode"))
        elif key == "shift_match":
            value = _match_text(base.get("shiftMatch"), names)
        elif key == "overtime_rules":
            value = _rules_text(base.get("overtimeRules") or [])
        else:
            value = _value(key, base.get(GROUP_MAP[key]), calendars)
        out.append((GROUP_LABELS[key], value))
    return out


def _no_change(current_values: list[tuple[str, str]], version: dict) -> PreviewResult:
    shown = "；".join(f"{label}：{value}" for label, value in current_values)
    return _refuse(f"要改的那一版已经是这样了：{shown}。不提交，也不发令牌。", "给的值和这一版的现值一样。", "不需要改；要改别的项或别的版本再说。")


def _group_body(base: dict, changes: dict, resolved: dict) -> dict:
    body = {k: base.get(k) for k in GROUP_FIELDS}
    for src, dst in GROUP_MAP.items():
        if src in changes:
            body[dst] = changes[src]
    if "settlement_mode" in changes:
        body["settlementMode"] = _parse_mode(changes["settlement_mode"])
    if "workPattern" in resolved:
        body["workPattern"] = resolved["workPattern"]
    if "shift_match" in resolved:
        body["shiftMatch"] = resolved["shift_match"]
    if "overtime_rules" in resolved:
        body["overtimeRules"] = resolved["overtime_rules"]
    body["recalculateAfterSave"] = False
    return body


def _default_shift_problem(body: dict, names: dict[str, str]) -> PreviewResult | None:
    """开着按打卡匹配时，上班班次是没有上班卡那天暂用的默认班次，必须是候选之一（后端也会拒，这里先说成人话）。"""
    candidates = (body.get("shiftMatch") or {}).get("candidates") or []
    shift_id = (body.get("workPattern") or {}).get("shiftId")
    if candidates and shift_id not in {c.get("shiftId") for c in candidates}:
        return _refuse(f"上班班次「{names.get(shift_id) or UNSET}」不在按打卡匹配的候选里（候选：{_match_text(body['shiftMatch'], names)}）。",
                       "开着按打卡匹配时，上班班次是没有能定班的上班卡那天暂用的默认班次，必须是候选之一。",
                       "让 HR 定：把上班班次换成候选之一（shift），或把它加进候选（shift_match），再预览。")
    return None


ANCHOR_WARNING = ("注意：今天在用的排班模式一换，这个组的员工分配上单独填过的基准日会全部清空，不能自动找回；要错开排班的人，"
                  "先在【员工分配】记下每人的基准日，改完再按新模式重填。新规则从以后某天开始的，现在不清空，到那天再处理。")


async def preview_group_update(api, token, p, periods):
    changes = p.get("changes")
    if (bad := _check_keys(changes, GROUP_LABELS, "考勤组") or _check_group_values(changes)) is not None:
        return bad
    match = await resolve.group(api, token, p["group"])
    current = await api.get_group(token, match["id"])
    picked = await pick_version(current, p, f"考勤组「{current['name']}」", lambda d: api.get_group_version(token, match["id"], d))
    if isinstance(picked, PreviewResult):
        return picked
    base, version = picked
    resolved = dict(changes)
    if set(patterns.PATTERN_KEYS) & set(changes):
        resolved["workPattern"] = await patterns.build(api, token, base.get("workPattern") or {}, changes)
    if "shift_match" in changes:
        parsed = await _parse_match(api, token, changes["shift_match"])
        if isinstance(parsed, PreviewResult):
            return parsed
        resolved["shift_match"] = parsed
    if "overtime_rules" in changes and "overtime_changes" in changes:
        return _refuse("overtime_rules（整组替换）和 overtime_changes（只改几项）只能给一个。")
    if "overtime_rules" in changes:
        resolved["overtime_rules"] = parse_overtime_rules(changes["overtime_rules"])
    if "overtime_changes" in changes:
        try:
            resolved["overtime_rules"] = merge_overtime(base.get("overtimeRules") or [], resolved.pop("overtime_changes"))
        except ValueError as err:
            return _refuse(f"加班规则改不了：{err}。", "加班规则的取值由 HR 定，这里不补。", "按 HR 给的改好写法再预览。")
    calendars: dict[str, str] = {}
    if "holiday_calendar_code" in changes:
        listed = await api.list_calendars(token)
        calendars = _calendar_names(listed)
        if changes["holiday_calendar_code"] is not None:
            resolved["holiday_calendar_code"] = _calendar_code(listed, str(changes["holiday_calendar_code"]))
    shows_calendar = bool(set(patterns.PATTERN_KEYS) & set(changes))
    shows_examples = bool({"pattern", "shift", "sequence", "shift_match", "generate_issues", "settlement_mode", *_LADDER_KEYS} & set(changes))
    shows_overtime = bool({"overtime_enabled", "overtime_rules", "overtime_changes", "pattern", "shift", "sequence", "shift_match", "settlement_mode"} & set(changes))
    shifts = await api.list_shifts(token) if shows_calendar or shows_examples or shows_overtime else []
    names = {s["id"]: s.get("name") or s.get("code") for s in shifts}
    diffs = _group_changes(base, resolved, shifts, calendars)
    if not diffs:
        return _no_change(_group_current(base, resolved, shifts, calendars), version)
    body = _with_version(_group_body(base, {k: v for k, v in resolved.items() if k in GROUP_MAP or k == "settlement_mode"}, resolved), version)
    if (bad := _default_shift_problem(body, names)) is not None:
        return bad
    if (bad := overtime_problem(body, shifts)) is not None:
        return bad
    impact = await api.preview_group_update(token, match["id"], body)
    text, s = render_config_impact(impact, periods, f"考勤组「{current['name']}」", diffs)
    s["version"] = version
    if shows_calendar or shows_examples or shows_overtime:
        extra = await examples.effect(api, token, body, shifts, examples.start_day(version["effectiveFrom"], today()),
                                      show_calendar=shows_calendar, show_examples=shows_examples, show_overtime=shows_overtime)
        text = f"{text}\n{extra}" if extra else text
    if (body.get("workPattern") or {}).get("type") != (base.get("workPattern") or {}).get("type"):
        text += f"\n{ANCHOR_WARNING}"
    return PreviewResult(f"改哪一版：{version['scope']}。\n{text}", s, {"groupId": match["id"], "body": body})


async def execute_group_update(api, token, payload):
    return await api.update_group(token, payload["groupId"], payload["body"])


# ---------- 班次 ----------

def _segment(seg: dict, index: int) -> dict:
    return {"index": index, "start": parse_clock(seg["start"]), "end": parse_clock(seg["end"])}


def _check_shift_values(changes: dict) -> PreviewResult | None:
    for key in SHIFT_TIME_KEYS:
        if key in changes and changes[key] is not None:
            try:
                parse_clock(changes[key])
            except ValueError:
                return _refuse(f"{SHIFT_LABELS[key]}「{changes[key]}」认不出，{CLOCK_WRITINGS}；不设写 null。")
    if "segments" in changes:
        segs = changes["segments"]
        try:
            ok = isinstance(segs, list) and bool(segs) and all(parse_clock(g["start"]) and parse_clock(g["end"]) for g in segs)
        except (ValueError, KeyError, TypeError):
            ok = False
        if not ok:
            return _refuse(f"打卡段要写成 [{{start, end}}, …]，按顺序给，时刻{CLOCK_WRITINGS}。")
    if "rest_breaks" in changes:
        try:
            parse_breaks(changes["rest_breaks"])
        except ValueError:
            return _refuse(f"班内休息要写成 [{{start, end}}, …]，时刻{CLOCK_WRITINGS}；没有班内休息写 []。")
    return None


def parse_breaks(value) -> list[dict]:
    """整组给：[{start, end}]，[] 即没有班内休息；按开始时刻排好。认不出抛 ValueError。"""
    if not isinstance(value, list):
        raise ValueError(value)
    try:
        out = [{"start": parse_clock(b["start"]), "end": parse_clock(b["end"])} for b in value]
    except (KeyError, TypeError) as err:
        raise ValueError(value) from err
    if not all(b["start"] and b["end"] for b in out):
        raise ValueError(value)
    return sorted(out, key=lambda b: minutes(b["start"]))


def breaks_text(breaks) -> str:
    return "、".join(f"{_hhmm(b['start'])}~{_hhmm(b['end'])}" for b in breaks or []) or "无"


def _shift_changes(base: dict, changes: dict) -> list[dict]:
    out = []
    for key, new in changes.items():
        label = SHIFT_LABELS[key]
        if key == "segments":
            old_segs = [(_hhmm(g["start"]), _hhmm(g["end"])) for g in base.get("segments") or []]
            new_segs = [(_hhmm(parse_clock(g["start"])), _hhmm(parse_clock(g["end"]))) for g in new]
            if old_segs != new_segs:
                out.append({"field": key, "label": label, "from": _seg_text(base.get("segments")), "to": _seg_text(_normalised_segments(new))})
        elif key == "rest_breaks":
            old_text, new_text = breaks_text(base.get("restBreaks")), breaks_text(parse_breaks(new))
            if old_text != new_text:
                out.append({"field": key, "label": label, "from": old_text, "to": new_text})
        else:
            old = base.get(SHIFT_MAP[key])
            value = parse_clock(new) if key in SHIFT_TIME_KEYS and new is not None else new
            if _hhmm(old) != _hhmm(value):
                out.append({"field": key, "label": label, "from": _show(key, old), "to": _show(key, value)})
    return out


def _normalised_segments(segments) -> list[dict]:
    return [_segment(seg, i) for i, seg in enumerate(segments)]


def _shift_current(base: dict, changes: dict) -> list[tuple[str, str]]:
    text = {"segments": lambda: _seg_text(base.get("segments")), "rest_breaks": lambda: breaks_text(base.get("restBreaks"))}
    return [(SHIFT_LABELS[k], text[k]() if k in text else _show(k, base.get(SHIFT_MAP[k]))) for k in changes]


def _shift_body(base: dict, changes: dict) -> dict:
    body = {k: base.get(k) for k in SHIFT_FIELDS} | {"restBreaks": base.get("restBreaks") or []}
    for src, dst in SHIFT_MAP.items():
        if src in changes:
            body[dst] = parse_clock(changes[src]) if src in SHIFT_TIME_KEYS and changes[src] is not None else changes[src]
    if "segments" in changes:
        body["segments"] = _normalised_segments(changes["segments"])
    if "rest_breaks" in changes:
        body["restBreaks"] = parse_breaks(changes["rest_breaks"])
    body["recalculateAfterSave"] = False
    return body


async def preview_shift_update(api, token, p, periods):
    changes = p.get("changes")
    if (bad := _check_keys(changes, SHIFT_LABELS, "班次") or _check_shift_values(changes)) is not None:
        return bad
    match = await resolve.shift(api, token, p["shift"])
    current = await api.get_shift(token, match["id"])
    picked = await pick_version(current, p, f"班次「{current['name']}」", lambda d: api.get_shift_version(token, match["id"], d))
    if isinstance(picked, PreviewResult):
        return picked
    base, version = picked
    diffs = _shift_changes(base, changes)
    if not diffs:
        return _no_change(_shift_current(base, changes), version)
    body = _with_version(_shift_body(base, changes), version)
    await shift_check.check(api, token, body)
    shows_examples = bool({"segments", "late_tolerance_minutes", "early_leave_tolerance_minutes"} & set(changes))
    shows_overtime = bool({"segments", "overtime_start_time", "lunch_start", "lunch_end", "rest_breaks", "punch_window_start", "punch_window_end"} & set(changes))
    if body.get("overtimeStartTime") is None and base.get("overtimeStartTime") is not None:
        using = [g["name"] for g in await api.list_groups(token) if g.get("overtimeEnabled") and match["id"] in patterns.referenced(g.get("workPattern") or {}, None)]
        if using:
            return _refuse(f"加班起算时刻不能清空：{'、'.join(using)} 正在统计加班并用着这个班次。", "没有起算时刻就不知道从几点开始算加班。", "先在这些组关掉统计加班，或者改成别的起算时刻。")
    impact = await api.preview_shift_update(token, match["id"], body)
    text, s = render_config_impact(impact, periods, f"班次「{current['name']}」", diffs)
    s["version"] = version
    if shows_examples or shows_overtime:
        text += "\n" + await examples.shift_effect(api, token, body, match["id"], show_examples=shows_examples, show_overtime=shows_overtime)
    return PreviewResult(f"改哪一版：{version['scope']}。\n{text}", s, {"shiftId": match["id"], "body": body})


async def execute_shift_update(api, token, payload):
    return await api.update_shift(token, payload["shiftId"], payload["body"])


VERSION_DOC = ("effective_from?（YYYY-MM-DD，新规则从哪天开始，由 HR 定；等于某版生效日即修正那一版）, undated_version?（true=改从一开始的那一版）")
register(ChangeKind("attendance_group_update", "Attendance.AttendanceGroups.Update", preview_group_update, execute_group_update,
                    "group, " + VERSION_DOC + ", changes{name?, holiday_calendar_code?（日历名称或编码，null=使用当年默认日历）, makeup_deadline_hours?（null=不限）, late_absence_grace_minutes?, late_absence_step_minutes?, "
                    "early_leave_absence_grace_minutes?, early_leave_absence_step_minutes?, generate_issues?, settlement_mode?（系统核算/全勤推定/人工核算）, pattern?（周固定/大小周/循环/轮换）, shift?, rest_days?（[]=一天都不休）, alt_rest_days?, "
                    "anchor_date?（大小周/轮换要是周一）, sequence?（循环逐日写班次名或「休」，轮换写班次顺序）, rotation_weeks?, "
                    "shift_match?（null=关；[{shift, start, end}]，时段由 HR 给，次日写「次日04:30」）, overtime_enabled?, "
                    "overtime_rules?（整组替换：[{category 工作日/休息日/法定节假日, compensation, multiplier, rounding_minutes?, rounding_mode?, daily_cap_minutes?, minimum_minutes?, rounding_tolerance_minutes?（只配合向下取整，小于取整步长）}]）, "
                    "overtime_changes?（只改加班规则的几项，其余沿用：[{category 可写「全部」, 要改的项…}]，项名同 overtime_rules，不设写 null）}"))
register(ChangeKind("shift_update", "Attendance.Shifts.Update", preview_shift_update, execute_shift_update,
                    "shift, " + VERSION_DOC + ", changes{name?, late_tolerance_minutes?, early_leave_tolerance_minutes?, flex_in_start?, flex_in_end?, work_duration_minutes?, "
                    "lunch_start?, lunch_end?, rest_breaks?（班内休息，只有固定班，整组替换 [{start,end}]，[]=没有；不打卡、不计工时）, segments?（[{start,end}]）, punch_window_start?, punch_window_end?, overtime_start_time?（HH:mm，次日写「次日HH:mm」，null=未设）, required_punch_count?（弹性班 2 或 4）}"))
