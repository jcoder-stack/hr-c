from datetime import date as date_cls

from ..backend import BackendError, HrcApi
from ..changes.resolve import ResolveError
from ..changes.resolve import employee as resolve_employee
from ..days import clock
from ..labels import label
from ..periods import parse_periods
from ..text import four_parts
from . import ToolOutcome, ToolSpec
from .find_employee import _account

SCOPE_NOTE = "没有排班的日子、窗口外的卡不归属任何排班日，这里看不到，核算也不用"

DESCRIPTION = (
    "某人某个周期或某段日期的打卡流水：按时间升序逐张列出，写明来源（企微 / 补卡生成 / HR 补录）与作废、"
    "被管理员校准取代、管理员校准的标注，跨零点的卡写明归属哪一天，结论给总卡数与作废、补卡、校准各几张。"
    "period 与 date_from / date_to 二选一。" + SCOPE_NOTE + "。只列流水，不分析判定；问某天为什么迟到、缺卡、旷工用 hrc_explain_day，"
    "问整月结果或月历用 hrc_get_employee_period。"
)

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "employee": {"type": "string", "description": "姓名或企微账号"},
        "period": {"type": "string", "description": "周期编码，如 2026-08；与 date_from / date_to 二选一"},
        "date_from": {"type": "string", "description": "YYYY-MM-DD，起始日期（含）；与 date_to 成对出现"},
        "date_to": {"type": "string", "description": "YYYY-MM-DD，结束日期（含）；可以跨周期"},
    },
    "required": ["employee"],
}

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "outcome": {"type": "string"},
        "employee": {"type": "object"},
        "range": {"type": "object"},
        "counts": {"type": "object", "description": "total / voided / makeup / calibrated"},
        "punches": {"type": "array", "items": {"type": "object", "description": "text 是展示行；belongsTo 是归属日（排班日）"}},
        "skipped": {"type": "array", "items": {"type": "string"}},
    },
}

NEXT_STEP = "某天为什么这么判 → hrc_explain_day（带日期）；整月结果 → hrc_get_employee_period；缺卡还能不能补 → hrc_classify_employee_issues。"

_MAKEUP = (1, "Makeup")
_CALIBRATED = (2, "Calibrated")


def _bad(text: str) -> ToolOutcome:
    return ToolOutcome(text, {"outcome": "bad_input"}, is_error=True)


def _md(iso: str) -> str:
    d = date_cls.fromisoformat(iso[:10])
    return f"{d.month}/{d.day}"


def _marks(p: dict) -> list[str]:
    marks = []
    if p.get("voided"):
        marks.append("作废")
    if p.get("superseded"):
        marks.append("被管理员校准取代")
    wecom = label("wecom_mark", p.get("weComMark"))
    if wecom:
        marks.append(wecom)
    return marks


def _line(p: dict, belongs_to: str) -> str:
    at = p["atLocal"]
    text = f"{_md(at)} {clock(at)} {label('punch_source', p.get('source'))}"
    marks = _marks(p)
    if marks:
        text += f"（{'、'.join(marks)}）"
    # 跨零点的夜班卡落在次日，不写归属会被当成次日的卡
    if at[:10] != belongs_to:
        text += f" · 归 {_md(belongs_to)}"
    return text


def _parse_args(arguments: dict) -> tuple[str | None, str | None, str | None] | ToolOutcome:
    period = str(arguments.get("period") or "").strip() or None
    start = str(arguments.get("date_from") or "").strip() or None
    end = str(arguments.get("date_to") or "").strip() or None
    if period and (start or end):
        return _bad("period 与 date_from / date_to 只能给一种。")
    if not period and not (start and end):
        return _bad("要给 period（如 2026-08），或者 date_from 与 date_to 成对给出。")
    if period:
        return period, None, None
    try:
        d0, d1 = date_cls.fromisoformat(start), date_cls.fromisoformat(end)
    except ValueError:
        return _bad(f"日期格式不对：{start} ~ {end}，要 YYYY-MM-DD。")
    if d0 > d1:
        return _bad(f"起始日期 {start} 晚于结束日期 {end}。")
    return None, start, end


def _collect(days: list[dict], start: str | None, end: str | None, seen: set, out: list[dict]) -> None:
    for day in sorted(days, key=lambda d: d.get("date") or ""):
        belongs_to = day.get("date")
        if not belongs_to or (start and belongs_to < start) or (end and belongs_to > end):
            continue
        for p in day.get("punches") or []:
            # 同一张卡在相邻两天的视图里都可能出现，时刻 + 来源 + 类型是后端登记字段里能认出同一张的组合
            key = (p.get("atLocal"), p.get("source"), p.get("kind"))
            if not p.get("atLocal") or key in seen:
                continue
            seen.add(key)
            out.append({**p, "_belongs": belongs_to})


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    parsed = _parse_args(arguments)
    if isinstance(parsed, ToolOutcome):
        return parsed
    period, start, end = parsed

    try:
        emp = await resolve_employee(api, token, str(arguments.get("employee", "")).strip())
    except ResolveError as err:
        return ToolOutcome(str(err), {"outcome": "unresolved"}, is_error=True)

    try:
        if period:
            codes = [period]
        else:
            codes = [p.code for p in parse_periods(await api.list_periods(token)) if p.date_from.isoformat() <= end and p.date_to.isoformat() >= start]
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}", {"outcome": "error"}, is_error=True)
    if not codes:
        return ToolOutcome(f"{start} ~ {end} 不在任何已登记的结算周期里。", {"outcome": "not_found"}, is_error=True)

    cards: list[dict] = []
    seen: set = set()
    skipped: list[str] = []
    summary: dict = {}
    for code in codes:
        try:
            view = await api.get_employee_period(token, code, emp["id"])
        except BackendError as err:
            if err.status != 404:
                return ToolOutcome(f"查询没有完成：{err.message}", {"outcome": "error"}, is_error=True)
            skipped.append(code)
            continue
        summary = summary or view.get("summary") or {}
        _collect(view.get("days") or [], start, end, seen, cards)
    if len(skipped) == len(codes):
        return ToolOutcome(f"{'、'.join(skipped)} 里没有这个人的排班或周期不存在", {"outcome": "not_found"}, is_error=True)

    cards.sort(key=lambda p: p["atLocal"])
    lines = [_line(p, p["_belongs"]) for p in cards]
    counts = {
        "total": len(cards),
        "voided": sum(1 for p in cards if p.get("voided")),
        "makeup": sum(1 for p in cards if p.get("source") in _MAKEUP),
        "calibrated": sum(1 for p in cards if p.get("weComMark") in _CALIBRATED),
    }

    account = _account(emp)
    scope = f"周期 {period}" if period else f"{start} ~ {end}"
    echo = (f"{emp.get('name')} / {account or '无企微账号'} / {summary.get('departmentName') or '无部门'} / "
            f"{summary.get('attendanceGroupName') or '无考勤组'} / {scope}")
    if cards:
        conclusion = f"{scope} 排班日打卡窗口内共 {counts['total']} 张卡（作废 {counts['voided']}、补卡 {counts['makeup']}、校准 {counts['calibrated']}）。"
    else:
        conclusion = f"{scope} 排班日打卡窗口内没有打卡。"
    if skipped:
        conclusion += f" {'、'.join(skipped)} 里没有这个人的排班，这部分没有数据。"
    basis = "\n".join(lines) if lines else "没有打卡"
    basis += f"\n{SCOPE_NOTE}。"

    structured = {
        "outcome": "ok",
        "employee": {"employeeId": emp.get("id"), "name": emp.get("name"), "account": account},
        "range": {"period": period, "dateFrom": start, "dateTo": end},
        "counts": counts,
        "punches": [
            {"at": p["atLocal"], "belongsTo": p["_belongs"], "source": label("punch_source", p.get("source")),
             "voided": bool(p.get("voided")), "superseded": bool(p.get("superseded")),
             "wecomMark": label("wecom_mark", p.get("weComMark")) or None, "text": t}
            for p, t in zip(cards, lines)
        ],
        "skipped": skipped,
    }
    return ToolOutcome(four_parts(echo, conclusion, basis, NEXT_STEP), structured)


SPEC = ToolSpec(
    name="hrc_list_punches",
    description=DESCRIPTION,
    input_schema=INPUT_SCHEMA,
    output_schema=OUTPUT_SCHEMA,
    permission="Attendance.Periods",
    handler=run,
)
