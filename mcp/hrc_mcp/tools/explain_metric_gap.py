"""单个数字和外部数字的比对：按后端口径拆算式、对照已知差异下结论。由 hrc_reconcile_metrics 的单个数字写法与逐行比对共用。"""
from ..backend import BackendError, HrcApi
from ..changes.resolve import ResolveError
from ..changes.resolve import employee as resolve_employee
from ..knowledge import KnowledgeBase, side, strip_codes
from ..labels import label
from ..metrics import METRICS, convert, fmt, parse_metric
from ..text import four_parts
from . import ToolOutcome
from .explain_day import _is_workday, confirmation_facts, conclusion_for
from .find_employee import _account

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "outcome": {"type": "string"},
        "employee": {"type": "object"},
        "period": {"type": "string"},
        "metric": {"type": "object"},
        "theirs": {"type": "object"},
        "ours": {"type": ["number", "string"], "description": "我们的数字；当天结果为文字"},
        "diff": {"type": ["number", "null"], "description": "我们减对方；当天结果比不了差值，为 null"},
        "direction": {"type": ["string", "null"]},
        "breakdown": {"type": "array", "items": {"type": "string"}},
        "matches": {"type": "object"},
        "entries": {"type": "array", "items": {"type": "object"}},
    },
}

KNOWLEDGE: KnowledgeBase | None = None

FEEDBACK = "这条结论如果和你的理解不符，告诉我，需要开发侧复核后更新。"

# D480：五类差异各自的措辞与下一步；authority 词照抄任务约定，不再套第二层「以…为准」
_CATEGORY_WORDS = {
    "A": "规则配置差异，改配置可与企微一致",
    "B": "设计口径不同，系统只有这一种算法",
    "C": "代码缺陷",
    "企微": "企微侧算错",
    "数据": "先补数据再比",
}
_AUTHORITY_PHRASE = {"ours": "以我们为准", "wecom": "以企微为准，我们要改", "data": "先补数据再比"}
_NEXT_BY_CATEGORY = {
    "A": "要与企微一致就改配置（hrc_preview_change），改完重算；不改就按我们的口径解释给对方。",
    "B": "口径不同不是错，出给薪资时讲清这一列的含义。",
    "C": "重算这个月（hrc_recalculate）后再比。",
    "企微": "以我们的为准，告知对方企微侧的算法问题。",
    "数据": "先补数据（导入 / 登记），再重算比较。",
}
_NO_ENTRY_NEXT = "逐日核对：hrc_get_employee_period 看这个月，hrc_explain_day 看具体某天。"

_AGREE_SIDE = {"系统低": "ours_lower", "系统高": "ours_higher"}


def _entry_view(e: dict) -> dict:
    text = {k: strip_codes(str(e[k] or "")) for k in ("claim", "ours", "basis", "example", "caveat")}
    return {"category": e["category"], "authority": e["authority"], "status": e["status"], **text}


def _display_value(value) -> str:
    if isinstance(value, bool):
        return str(value)
    if isinstance(value, int):
        return str(value)
    if isinstance(value, float):
        return str(int(value)) if value.is_integer() else str(value)
    return str(value)


def _match(entries: list[dict], direction: str | None) -> tuple[list[dict], list[dict], list[dict], list[dict]]:
    """按 metric 命中的条目分组：explains（方向一致或双向）、contradicts（方向相反）、fixed（已修复）；
    direction 为「一致」或 None（DayStatus 没有方向）时不主张解释，生效条目全部留给调用方当「相关口径」列出。"""
    fixed = [e for e in entries if e["status"] == "已修复"]
    effective = [e for e in entries if e["status"] == "生效"]
    if direction is None or direction == "一致":
        return [], [], fixed, effective
    agree = _AGREE_SIDE[direction]
    explains = [e for e in effective if side(e) in ("either", agree)]
    contradicts = [e for e in effective if e not in explains]
    return explains, contradicts, fixed, []


def _explanation(explains: list[dict], contradicts: list[dict], effective: list[dict], fixed: list[dict], metric_name: str) -> str:
    if explains:
        first = explains[0]
        return (f" 可能的原因有 {len(explains)} 条已知差异，最贴合的是：{_CATEGORY_WORDS[first['category']]}——"
                f"{strip_codes(first['ours'])}。{_AUTHORITY_PHRASE[first['authority']]}。")
    if contradicts:
        return f" 知识库里 {len(contradicts)} 条关于{metric_name}的差异方向都与这次相反，解释不了这个差异，需要单独查。"
    if not effective:
        if fixed:
            return " 这个指标没有仍在生效的已知差异条目，需要单独查，我不能替你归因。"
        return " 这个指标没有已知差异条目，需要单独查，我不能替你归因。"
    return ""


def _next_step(explains: list[dict], fixed: list[dict]) -> str:
    if explains:
        return _NEXT_BY_CATEGORY[explains[0]["category"]]
    if fixed:
        return _NEXT_BY_CATEGORY["C"]
    return _NO_ENTRY_NEXT


def _basis_lines(breakdown: list[str], explains: list[dict], contradicts: list[dict], fixed: list[dict], referenced: list[dict]) -> list[str]:
    lines = ["我们的算式："] + list(breakdown)
    for e in explains:
        lines.append(f"- 企微：{strip_codes(e['claim'])}；我们：{strip_codes(e['ours'])}；依据：{strip_codes(e['basis']) or '无'}；"
                      f"例子：{e['example']}；注意：{strip_codes(e['caveat'])}")
    for e in contradicts:
        lines.append(f"- （方向相反，解释不了这次差异）企微：{strip_codes(e['claim'])}；我们：{strip_codes(e['ours'])}")
    for e in fixed:
        lines.append(f"曾有代码缺陷「{strip_codes(e['ours'])}」，已修复；如果这个月的数字是修复前算的还可能受它影响，重算后消失。")
    for e in referenced:
        lines.append(f"- 相关口径：{strip_codes(e['claim'])}（我们：{strip_codes(e['ours'])}）")
    return lines


def _confirmation_sentence(day: dict) -> str:
    """这天 HR 已确认无误（判定成立）或之前的确认已失效，没有就是空串；只在工作日说，与 hrc_explain_day 一致。"""
    facts = confirmation_facts(day) if _is_workday(day) else None
    if facts is None:
        return ""
    kind, detail = facts
    return f"。这天 HR 已确认无误（{detail}），判定成立" if kind == "active" else f"。这天之前的确认无误已失效：{detail}"


class RowError(Exception):
    """单行比对做不下去：outcome 给结构化结果，message 是人话。"""

    def __init__(self, outcome: str, message: str):
        super().__init__(message)
        self.outcome, self.message = outcome, message


_COUNT_PAIRS = {"LateMinutes": "LateCount", "EarlyLeaveMinutes": "EarlyLeaveCount"}
_MINUTE_OF = {count: minute for minute, count in _COUNT_PAIRS.items()}


def unit_problem(metric, display_unit: str) -> str | None:
    if display_unit in {metric.unit, *metric.extra_units}:
        return None
    base = f"「{metric.name}」的单位是 {metric.unit}，不支持「{display_unit}」"
    if display_unit == "次" and metric.key in _COUNT_PAIRS:
        return f"{metric.name}按{metric.unit}比；要比次数用「{METRICS[_COUNT_PAIRS[metric.key]].name}」。{base}"
    if metric.key in _MINUTE_OF and display_unit in ("分钟", "小时"):
        return f"{metric.name}按次比；要比{display_unit}用「{METRICS[_MINUTE_OF[metric.key]].name}」。{base}"
    return base


NOT_COMPARABLE_SAYS = {
    "人工核算": "这个人这个周期是人工核算，系统不算日结果，月报这一行不出数字，以 HR 人工核算表为准",
    "全勤推定": "这个人这个周期是全勤推定，工作日不看打卡、按全勤算，和企微的打卡数字没有可比性",
}
PRESUMED_DAYS_NOTE = "本周期有 {n} 天按全勤推定、不看打卡"


def mode_verdict(mode: str, punch_based: bool) -> tuple[str, str | None]:
    """核算方式（中文名）对一个指标的判定：人工核算整月不比；全勤推定只有打卡类不比。单人与全员对账共用这一条规则。"""
    if mode == "人工核算" or (mode == "全勤推定" and punch_based):
        return "not_comparable", NOT_COMPARABLE_SAYS[mode]
    return "compare", None


def settlement_verdict(view: dict, metric_key: str) -> tuple[str, str | None, int]:
    """按这个人本周期的核算方式判这个指标能不能和企微比：返回 (「compare」或「not_comparable」, 不比时的说法, 全勤推定的工作日数)。
    口径与月报一致取 summary.settlementMode：人工核算整月不比；全勤推定只有打卡类不比；系统核算的月份里
    月中换组留下的全勤推定天照比，只把天数带回去让调用方注明。"""
    mode = label("settlement_mode", (view.get("summary") or {}).get("settlementMode"))
    verdict, says = mode_verdict(mode, METRICS[metric_key].punch_based)
    if verdict == "not_comparable":
        return verdict, says, 0
    if mode == "全勤推定":
        return "compare", None, 0
    presumed = sum(1 for d in view.get("days") or []
                   if _is_workday(d) and label("settlement_mode", d.get("settlementMode")) == "全勤推定")
    return "compare", None, presumed


def compare_row(view: dict, emp: dict, period: str, metric_key: str, their_value, their_unit: str | None,
                date: str | None = None, their_source: str | None = None) -> dict:
    """拿一个人的周期视图比对一个声称值。返回结构化字段（ours / diff / direction / theirs / matches / entries 等）
    以及供措辞用的 first_line、groups；单位与指标合法性由调用方先校验，数字不合法与当天不在视图里抛 RowError。"""
    assert KNOWLEDGE is not None
    metric = METRICS[metric_key]
    display_unit = their_unit or metric.unit

    verdict, says, presumed_days = settlement_verdict(view, metric_key)
    if verdict == "not_comparable":
        return {
            "not_comparable": True,
            "employee": {"employeeId": emp.get("id"), "name": emp.get("name"), "account": _account(emp)},
            "period": period,
            "metric": {"key": metric_key, "name": metric.name, "unit": metric.unit},
            "theirs": {"value": their_value, "unit": None if metric_key == "DayStatus" else display_unit, "source": their_source},
            "settlementMode": label("settlement_mode", (view.get("summary") or {}).get("settlementMode")),
            "says": says,
        }
    presumed_days = presumed_days if metric.punch_based and metric_key != "DayStatus" else 0

    if metric_key == "DayStatus":
        day = next((d for d in (view.get("days") or []) if d.get("date") == date), None)
        if day is None:
            raise RowError("not_in_view", f"{date} 不在 {period} 的排班里（这天可能在入职前 / 离职后，或本月还没排班）")
        ours_value = conclusion_for(day)
        theirs_value = str(their_value)
        diff = None
        direction = None
        breakdown = metric.breakdown(view, date)
        # conclusion_for 末尾自带句号，套进「」里会变成「……。」，去掉才是一句完整引述
        first_line = f"我们判「{ours_value.rstrip('。')}」，对方说「{theirs_value}」"
        first_line += _confirmation_sentence(day)
        theirs_structured = {"value": their_value, "unit": None, "source": their_source, "normalized": theirs_value}
    else:
        try:
            theirs_raw = float(their_value)
        except (TypeError, ValueError):
            raise RowError("bad_value", f"「{their_value}」不是数字") from None
        theirs_value = convert(theirs_raw, display_unit, metric.unit)
        ours_value = metric.value(view, None) or 0
        diff = round(ours_value - theirs_value, 2)
        direction = "系统高" if diff > 0 else "系统低" if diff < 0 else "一致"
        breakdown = metric.breakdown(view, None)
        if diff == 0:
            first_line = "两边一致"
        else:
            verb = "高" if diff > 0 else "低"
            first_line = f"我们 {fmt(ours_value, metric.unit)}，对方 {fmt(theirs_value, metric.unit)}，我们比对方{verb} {fmt(abs(diff), metric.unit)}"
        theirs_structured = {"value": their_value, "unit": display_unit, "source": their_source, "normalized": theirs_value}
    if presumed_days:
        first_line += "；" + PRESUMED_DAYS_NOTE.format(n=presumed_days)

    entries = KNOWLEDGE.for_metric(metric_key)
    explains, contradicts, fixed, referenced = _match(entries, direction)
    return {
        "employee": {"employeeId": emp.get("id"), "name": emp.get("name"), "account": _account(emp)},
        "period": period,
        "metric": {"key": metric_key, "name": metric.name, "unit": metric.unit},
        "theirs": theirs_structured,
        "ours": ours_value,
        "diff": diff,
        "direction": direction,
        "breakdown": breakdown,
        "matches": {
            "explains": [strip_codes(e["claim"]) for e in explains],
            "contradicts": [strip_codes(e["claim"]) for e in contradicts],
            "fixed": [strip_codes(e["claim"]) for e in fixed],
        },
        "entries": [_entry_view(e) for e in entries],
        **({"presumedDays": presumed_days} if presumed_days else {}),
        "first_line": first_line,
        "groups": {"explains": explains, "contradicts": contradicts, "fixed": fixed, "referenced": referenced,
                   "effective": [e for e in entries if e["status"] == "生效"]},
    }


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    if KNOWLEDGE is None:
        return ToolOutcome("知识库未装载", {"outcome": "no_knowledge"}, is_error=True)

    query = str(arguments.get("employee", "")).strip()
    period = str(arguments.get("period", "")).strip()
    metric_text = str(arguments.get("metric", "")).strip()
    raw_their_value = arguments.get("their_value")
    their_unit_arg = arguments.get("their_unit")
    their_source = arguments.get("their_source")
    date_str = arguments.get("date")

    key = parse_metric(metric_text, KNOWLEDGE.metric_names)
    if key is None:
        names = "、".join(KNOWLEDGE.metric_names[k] for k in METRICS if k in KNOWLEDGE.metric_names)
        return ToolOutcome(f"没有「{metric_text}」这个指标；可选：{names}", {"outcome": "bad_metric"}, is_error=True)
    metric = METRICS[key]
    is_day_status = key == "DayStatus"

    if is_day_status and not date_str:
        return ToolOutcome(f"「{metric.name}」需要 date（格式 YYYY-MM-DD）", {"outcome": "bad_input"}, is_error=True)

    display_unit = their_unit_arg or metric.unit
    if not is_day_status and (problem := unit_problem(metric, display_unit)):
        return ToolOutcome(problem, {"outcome": "bad_unit"}, is_error=True)

    try:
        emp = await resolve_employee(api, token, query)
    except ResolveError as err:
        return ToolOutcome(str(err), {"outcome": "unresolved"}, is_error=True)

    try:
        view = await api.get_employee_period(token, period, emp["id"])
    except BackendError as err:
        if err.status == 404:
            return ToolOutcome(f"{period} 里没有这个人的排班或周期不存在", {"outcome": "not_found"}, is_error=True)
        return ToolOutcome(f"查询没有完成：{err.message}", {"outcome": "error"}, is_error=True)

    account = _account(emp)
    unit_part = f" {display_unit}" if display_unit != "文字" else ""
    echo = f"你给我的是：{account or query} / {period} / {metric.name} = {_display_value(raw_their_value)}{unit_part}（{their_source or '来源未说明'}）"

    try:
        row = compare_row(view, emp, period, key, raw_their_value, their_unit_arg, date_str, their_source)
    except RowError as err:
        return ToolOutcome(err.message, {"outcome": err.outcome}, is_error=True)

    if row.get("not_comparable"):
        structured = {"outcome": "not_comparable", **{k: v for k, v in row.items() if k not in ("not_comparable", "says")}}
        next_step = "按 HR 人工核算表核对，这里不比对。" if row["settlementMode"] == "人工核算" else "全勤推定的打卡数字不用再查差异，这里不比对。"
        basis = f"核算方式：{row['settlementMode']}（取自这个人本周期的月报汇总），所以这里不给我们的值与差值。"
        return ToolOutcome(four_parts(echo, row["says"] + "。", basis, next_step), structured)

    groups = row["groups"]
    explains, contradicts, fixed, referenced = groups["explains"], groups["contradicts"], groups["fixed"], groups["referenced"]
    explanation = _explanation(explains, contradicts, groups["effective"], fixed, metric.name)
    conclusion = row["first_line"] + "。" + explanation

    cited = bool(explains or contradicts or fixed or referenced)
    next_step = _next_step(explains, fixed)
    if cited:
        next_step = next_step + " " + FEEDBACK

    basis = "\n".join(_basis_lines(row["breakdown"], explains, contradicts, fixed, referenced))

    structured = {"outcome": "ok", **{k: v for k, v in row.items() if k not in ("first_line", "groups")}}
    return ToolOutcome(four_parts(echo, conclusion, basis, next_step), structured)
