from datetime import date, datetime, timedelta

import httpx

from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..days import TENANT_TZ
from ..labels import label
from ..periods import PUNCH_NOT_IMPORTED, _punch_reason, parse_periods
from ..text import four_parts
from . import ToolOutcome, ToolSpec
from .find_employee import _account, _departments

DESCRIPTION = (
    "列出某个周期内谁入职、谁离职，并给处理状态：入职的是否已分组、企微账号是否已绑，离职的是否离职后仍有打卡。"
    "按周期起止日期算（跨月周期成立）。HR 问「这个月新来了谁」「新来的分好组了吗」「离职的处理干净没有」时用它。"
    "不要用它找某个人（用 hrc_find_employee），也不要用它看全部配置问题（用 hrc_list_setup_issues）。"
)
INPUT_SCHEMA = {"type": "object", "properties": {"period": {"type": "string", "description": "周期编码，如 2026-09"}}, "required": ["period"]}
_ROW = {"type": "object", "properties": {
    "account": {"type": "string", "description": "企微账号，没有时是姓名"}, "department": {"type": "string"}, "date": {"type": "string"},
    "grouped": {"type": ["boolean", "null"]}, "daysWithoutGroup": {"type": ["integer", "null"], "description": "周期内有分配断档时没有考勤组的天数"},
    "bound": {"type": "boolean"}, "punchesAfterLeaving": {"type": ["boolean", "null"], "description": "本周期或紧接的下个周期里离职后仍有打卡"},
    "nextPeriodCheck": {"type": ["string", "null"], "description": "下个周期的核对结果：punches / clean / not_imported / not_started / unavailable；没有下个周期或不需要核对时为空"}}}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "period": {"type": "string"}, "dateFrom": {"type": "string"}, "dateTo": {"type": "string"},
    "joined": {"type": "array", "items": _ROW}, "left": {"type": "array", "items": _ROW},
    "nextPeriod": {"type": ["string", "null"], "description": "核对离职后打卡时一并查的下个周期编码"},
    "statusUnavailable": {"type": "boolean", "description": "配置问题没取到，状态未知"}}}

_NO_ASSIGNMENT = "无分配"
_ASSIGNMENT_GAP = "分配断档"
_PUNCH_AFTER_LEAVING = "离职后仍有打卡"


def _flagged_ids(rows: list[dict], wanted: str) -> set[str]:
    return {r["employeeId"] for r in rows if r.get("employeeId") and label("setup_issue", r.get("type")) == wanted}


def _gap_days(rows: list[dict]) -> dict[str, int]:
    days: dict[str, int] = {}
    for r in rows:
        if r.get("employeeId") and label("setup_issue", r.get("type")) == _ASSIGNMENT_GAP:
            days[r["employeeId"]] = days.get(r["employeeId"], 0) + (r.get("missingDays") or 0)
    return days


def _row(emp: dict, day: str) -> dict:
    account = _account(emp)
    return {"account": account or emp.get("name") or "", "department": "；".join(d for d in _departments(emp) if d) or "无部门",
            "date": day, "bound": bool(account)}


async def _next_period_punches(api: HrcApi, token: str, date_to: str, leaver_ids: set[str], today: date) -> tuple[str | None, str | None, set[str]]:
    """离职后的打卡可能落在下个周期：返回（下个周期编码, 核对结果, 有打卡的员工 id）。没有下个周期时编码为空。"""
    try:
        periods = parse_periods((await api.list_periods(token)) or [])
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError):
        return None, "unavailable", set()
    following = date.fromisoformat(date_to) + timedelta(days=1)
    nxt = next((p for p in periods if p.date_from == following), None)
    if nxt is None:
        return None, None, set()
    # 后端总会预建下个周期，核对正在进行的周期时它存在但还没开始，没有打卡可查
    if nxt.date_from > today:
        return nxt.code, "not_started", set()
    try:
        if _punch_reason(await api.get_period(token, nxt.code), today) == PUNCH_NOT_IMPORTED:
            return nxt.code, "not_imported", set()
        rows = (await api.list_setup_issues(token, nxt.code)).get("items") or []
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError):
        return nxt.code, "unavailable", set()
    return nxt.code, "checked", _flagged_ids(rows, _PUNCH_AFTER_LEAVING) & leaver_ids


def _text(row: dict, status: str) -> str:
    return f"{row['account']} · {row['department']} · {row['date']} · {status}"


async def run(api: HrcApi, token: str, arguments: dict, today: date | None = None) -> ToolOutcome:
    today = today or datetime.now(TENANT_TZ).date()
    code = str(arguments.get("period", "")).strip()
    try:
        period = await api.get_period(token, code)
    except Unauthorized:
        raise
    except Forbidden:
        return ToolOutcome("没有查看周期的权限，请找管理员开通。", {"period": code}, is_error=True)
    except BackendError as err:
        if err.status == 404:
            return ToolOutcome(f"没有找到周期 {code}，请确认周期编码（如 2026-09）。", {"period": code}, is_error=True)
        return ToolOutcome(f"周期 {code} 没读到：{err.message}", {"period": code}, is_error=True)
    except httpx.HTTPError:
        return ToolOutcome("暂时连不上后端，没能读到周期信息，稍后再试。", {"period": code}, is_error=True)
    date_from, date_to = str(period["dateFrom"])[:10], str(period["dateTo"])[:10]
    try:
        employees = await api.all_employees(token)
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError) as err:
        reason = err.message if isinstance(err, BackendError) else "暂时连不上后端"
        return ToolOutcome(f"员工名单没取到：{reason}", {"period": code}, is_error=True)

    status_unavailable = False
    ungrouped: set[str] = set()
    punched: set[str] = set()
    gaps: dict[str, int] = {}
    try:
        rows = (await api.list_setup_issues(token, code)).get("items") or []
        ungrouped, punched, gaps = _flagged_ids(rows, _NO_ASSIGNMENT), _flagged_ids(rows, _PUNCH_AFTER_LEAVING), _gap_days(rows)
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError):
        status_unavailable = True

    joined, left, leaver_rows = [], [], []
    for emp in employees:
        for span in emp.get("employments") or []:
            hire, leave = (span.get("hireDate") or "")[:10], (span.get("leaveDate") or "")[:10]
            if hire and date_from <= hire <= date_to:
                row = _row(emp, hire)
                no_group = emp["id"] in ungrouped
                row["daysWithoutGroup"] = None if no_group else gaps.get(emp["id"])
                row["grouped"] = None if status_unavailable else not no_group and emp["id"] not in gaps
                joined.append(row)
            if leave and date_from <= leave <= date_to:
                row = _row(emp, leave)
                row["punchesAfterLeaving"] = None if status_unavailable else emp["id"] in punched
                left.append(row)
                leaver_rows.append((emp["id"], row))
    next_code, next_state, next_punched = None, None, set()
    # 本周期已查到离职后有打卡的不必再查下个周期
    pending = {eid for eid, row in leaver_rows if row["punchesAfterLeaving"] is False}
    if pending:
        next_code, next_state, next_punched = await _next_period_punches(api, token, date_to, pending, today)
    if next_state:
        for eid, row in leaver_rows:
            if eid in pending:
                row["nextPeriodCheck"] = "punches" if eid in next_punched else "clean" if next_state == "checked" else next_state
                row["punchesAfterLeaving"] = True if eid in next_punched else row["punchesAfterLeaving"]
    # 未处理的排前，再按日期；状态没取到时入职的只按是否绑账号再按日期排，离职的只按日期
    joined.sort(key=lambda r: (r["grouped"] is not False and r["bound"], r["date"]))
    left.sort(key=lambda r: (not r["punchesAfterLeaving"], r["date"]))

    n_ungrouped = sum(r["grouped"] is False for r in joined)
    n_unbound = sum(not r["bound"] for r in joined)
    n_punched = sum(bool(r["punchesAfterLeaving"]) for r in left)
    structured = {"period": code, "dateFrom": date_from, "dateTo": date_to, "joined": joined, "left": left, "nextPeriod": next_code, "statusUnavailable": status_unavailable}

    echo = f"{code}（{date_from} 至 {date_to}）的入职与离职名单"
    if not joined and not left:
        conclusion = "这个周期没有人入职或离职。"
        basis = f"按任职段的入职日、离职日落在 {date_from} 至 {date_to} 内来数，两张名单都是空的。"
        return ToolOutcome(four_parts(echo, conclusion, basis, "要看别的周期，换个周期编码再问。"), structured)

    # 绑没绑账号看员工自己的企微账号，不依赖配置问题，状态没取到时照样能报
    join_part = f"入职 {len(joined)} 人" + (f"（未绑账号 {n_unbound}）" if status_unavailable else f"（未分组 {n_ungrouped}、未绑账号 {n_unbound}）")
    left_part = f"离职 {len(left)} 人" + ("" if status_unavailable else f"（离职后仍有打卡 {n_punched}）")
    conclusion = f"{join_part}，{left_part}。"
    if status_unavailable:
        conclusion += "配置问题没取到，分组和打卡状态未知，名单照给。"

    def lines(items: list[dict], status) -> list[str]:
        return [f"  - {_text(r, status(r))}" for r in items] or ["  - 无"]

    def join_status(r: dict) -> str:
        if r["grouped"] is None:
            grouped = "分组状态没取到"
        elif r["grouped"]:
            grouped = "已分组"
        else:
            grouped = f"有 {r['daysWithoutGroup']} 天没有考勤组" if r.get("daysWithoutGroup") else "未分组"
        return grouped + ("" if r["bound"] else "、未绑账号")

    def left_status(r: dict) -> str:
        check = r.get("nextPeriodCheck")
        if r["punchesAfterLeaving"] is None:
            return "状态没取到"
        if r["punchesAfterLeaving"]:
            return f"下个周期（{next_code}）仍有打卡" if check == "punches" else "离职后仍有打卡"
        if check == "not_started":
            return "下个周期还没开始，到时再核对"
        if check == "not_imported":
            return "下个周期的打卡还没导，暂不能确认"
        if check == "unavailable":
            return "本周期内离职后无打卡，下个周期没取到，未核对"
        return "离职后无打卡（已核对到下个周期）" if check == "clean" else "本周期内离职后无打卡"

    if next_state == "checked":
        scope = f"离职后打卡核对到本周期末（{date_to}）和下个周期（{next_code}）已导入的打卡。"
    elif next_state == "not_imported":
        scope = f"离职后打卡核对到本周期末（{date_to}）；下个周期（{next_code}）的打卡还没导，那部分暂不能确认。"
    elif next_state == "not_started":
        scope = f"离职后打卡只核对到本周期末（{date_to}）；下个周期（{next_code}）还没开始，到时再核对。"
    elif next_state == "unavailable":
        scope = f"离职后打卡只核对到本周期末（{date_to}）；下个周期{f'（{next_code}）' if next_code else ''}没取到，那部分没核对。"
    else:
        scope = f"离职后打卡只核对到本周期末（{date_to}）。"

    basis = "\n".join([f"入职 {len(joined)} 人（未处理的在前）：", *lines(joined, join_status), f"离职 {len(left)} 人（未处理的在前）：", *lines(left, left_status)]
                      + ([scope] if left and not status_unavailable else []))
    steps = []
    if n_ungrouped:
        steps.append("未分组的用 hrc_preview_change 的 assignment_batch 预览分组")
    if n_unbound:
        steps.append("未绑账号的先用 hrc_list_unbound_accounts 看待绑账号，再用 account_bind 预览绑定")
    if n_punched:
        steps.append("离职后仍有打卡的先用 hrc_describe_config 查这个人的离职日期，必要时用 termination 预览修正")
    if next_state == "not_imported":
        steps.append(f"下个周期（{next_code}）的打卡导入后再问一次，才能确认离职后有没有打卡（导入用 hrc_bulk_import）")
    if status_unavailable:
        steps.append("稍后再问一次，或用 hrc_list_setup_issues 直接看配置问题")
    return ToolOutcome(four_parts(echo, conclusion, basis, "；".join(steps) + "。" if steps else "名单上没有要处理的，不用做什么。"), structured)


SPEC = ToolSpec(name="hrc_list_staff_changes", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Periods", handler=run)
