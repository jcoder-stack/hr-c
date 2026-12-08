import asyncio
from datetime import date

import httpx

from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..changes.resolve import ResolveError
from ..changes.resolve import employee as resolve_employee
from ..days import clock, is_active_correction, is_confirm_correction, is_shift_mismatch_pending, minutes
from ..labels import label
from ..periods import local_time
from ..requests_check import annotation, describe_adjustment, fragmented_only, kind_text
from ..text import four_parts
from . import ToolOutcome, ToolSpec
from .find_employee import _account

DESCRIPTION = (
    "某人某个周期内的请假、外出、出差、补卡单与人工纠正，按日期排成一张时间线，每行先写状态，再写单据上的时长或时刻、事由；"
    "已通过的「生效」，审批中的「未计入核算」（后端只算已通过的单，通过并重新导入后才计入），已撤销、已驳回的「不生效」；"
    "跨周期的请假 / 外出 / 出差单，单据行照整张单原文，下面另给「其中计入本周期」的天数与时长（天数按月报口径，半天假算 0.5 天；还没核算的日子会注明；落在班次与打卡不符待处理的天与月报一样不计入，注明「另有 N 天班次不符待处理，未计入」，非跨周期的单有这种天也给这一行），结论里的合计也只算计入本周期的部分；被申请口径折算的单（起步、取整，如请假半小时按 1 小时计）在单据行下用「⚠ 系统按…计」标出单据原本时长与原因，时刻零碎的请假（开始或结束不在整点、半点或班次分界上；零碎本身不改分钟，只有零碎这一条原因时用「⚠ 单据时刻零碎」标出时刻，不足起步的仍按起步计，那一行改用「⚠ 系统按…计」）；HR 纠正补录的单单独标出；「确认无误」只是 HR 核对后标记这天已看过、不改数字，与会改数字的纠正分开列。HR 问「这个人这个月请了哪些假」「补过几次卡」「我们给这个人做过哪些纠正」时用它，可用 kinds 只看某几类。"
    "不要用它看全员哪些单被折算或时刻零碎（用 hrc_list_adjusted_requests），不要用它看某天为什么这么判（用 hrc_explain_day），也不要用它看月度汇总（用 hrc_get_employee_period）。"
)

# 类型的固定顺序：同日排序与结论里的列举都按它；纠正与确认无误排最后，同日单据在前、纠正在后
_KINDS = ("请假", "外出", "出差", "补卡", "纠正", "确认无误")
# 纠正与确认无误来自同一个接口，只取一次再按类型分开
_CORRECTION_KINDS = ("纠正", "确认无误")
# 时长类单据：只有它们在周期视图里有逐单计入明细，补卡不是时长类
_DURATION_KINDS = ("请假", "外出", "出差")
_ENDPOINT = {"请假": "leave", "外出": "outing", "出差": "business-trip", "补卡": "makeup"}
_UNIT = {"请假": "张", "外出": "张", "出差": "张", "补卡": "次", "纠正": "条", "确认无误": "条"}
_INEFFECTIVE = ("已撤销", "已驳回")
_PENDING = "审批中"
_REJECTED = "已驳回"
_STATE_TEXT = {"effective": "生效", "pending": "未计入核算", "ineffective": "不生效"}
# 事由是员工自由填写的长文本，截断只为一行能读完，不是业务口径
_TEXT_CAP = 60

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "employee": {"type": "string", "description": "姓名或企微账号"},
        "period": {"type": "string", "description": "周期编码，如 2026-09"},
        "kinds": {"anyOf": [{"type": "array", "items": {"type": "string", "enum": list(_KINDS)}}, {"type": "string", "enum": list(_KINDS)}],
                  "description": "只看这几类；不传为全部，只看一类时也可直接给类名"},
    },
    "required": ["employee", "period"],
}

_ITEM = {"type": "object", "properties": {
    "date": {"type": "string"}, "dateTo": {"type": "string"}, "kind": {"type": "string", "enum": list(_KINDS)},
    "detail": {"type": "string"}, "status": {"type": "string"},
    "state": {"type": "string", "enum": list(_STATE_TEXT),
              "description": "effective 已通过或有效的纠正；pending 审批中，通过并重新导入前不计入核算；ineffective 已撤销、已驳回"},
    "hrAdded": {"type": "boolean", "description": "HR 纠正补录的单"},
    "crossPeriod": {"type": "boolean", "description": "单据日期超出这个周期，时长为整张单"},
    "inPeriod": {"type": "object", "description": "已通过的请假 / 外出 / 出差单计入本周期的部分，与月报同口径；没取到时不给",
                 "properties": {"days": {"type": "array", "items": {"type": "string"}, "description": "计入分钟大于 0 的日期"},
                                "dayCount": {"type": "number", "description": "按月报口径折算的天数，半天假与折算后的分钟会出现小数"},
                                "minutes": {"type": "integer"}, "uncalculatedDays": {"type": "integer"},
                                "shiftMismatchPendingDays": {"type": "integer", "description": "单据覆盖的班次与打卡不符待处理的天数，这些天月报不计，处理后才计入"},
                                "calculated": {"type": "boolean"}}},
    "adjustments": {"type": "array", "description": "被申请口径折算或时刻零碎的日子：系统计入的分钟与单据原本分钟不同，或时刻零碎（零碎本身不改分钟，不足起步的仍按起步计），原因取自后端；没有时不给",
                    "items": {"type": "object", "properties": {"date": {"type": "string"}, "rawMinutes": {"type": "integer"},
                                                               "effectiveMinutes": {"type": "integer"}, "reason": {"type": "string"},
                                                               "fragmentedOnly": {"type": "boolean", "description": "只有时刻零碎这一条原因，分钟没有被改；其余行没有这个字段"}}}}}}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "employee": {"type": "string", "description": "企微账号，没有时是姓名"},
    "period": {"type": "string"},
    "counts": {"type": "object", "description": "类名 → {total, ineffective, pending, hrAdded}；只含取到的类"},
    "items": {"type": "array", "items": _ITEM},
    "failed": {"type": "array", "items": {"type": "string"}, "description": "没取到的类，不按 0 算"},
    "inPeriod": {"type": "object", "description": "类名 → {dayCount, minutes, uncalculatedDays, shiftMismatchPendingDays}：已通过的单计入本周期的合计，天数按月报口径折算；周期视图没取到时不给",
                 "additionalProperties": {"type": "object", "properties": {"dayCount": {"type": "number"}, "minutes": {"type": "integer"},
                                                                          "uncalculatedDays": {"type": "integer"},
                                                                          "shiftMismatchPendingDays": {"type": "integer"}}}},
    "adjustedCount": {"type": "integer", "description": "被折算（起步、取整、相连合算）或时刻零碎的单数；没有时不给"}}}

NEXT_STEP = "某天为什么这么判 → hrc_explain_day（带日期）；要补单或纠正 → hrc_preview_change。"


def _iso(value) -> str:
    return str(value or "")[:10]


def _md(iso: str) -> str:
    d = date.fromisoformat(iso)
    return f"{d.month}/{d.day}"


def _span(item: dict) -> str:
    return _md(item["date"]) if item["dateTo"] == item["date"] else f"{_md(item['date'])}–{_md(item['dateTo'])}"


def _join(*parts) -> str:
    return " · ".join(p for p in parts if p)


def _one_line(text: str | None, what: str) -> str | None:
    flat = " ".join(str(text or "").split())
    if not flat:
        return None
    return flat if len(flat) <= _TEXT_CAP else f"{flat[:_TEXT_CAP]}…（{what}较长，见单据）"


def _hhmm(utc: str | None) -> str:
    return local_time(utc)[-5:]


def _time_of_day(r: dict) -> str | None:
    """单日单据的起止：有半天就写上午 / 下午，有换算到班次的本地时刻或原始时刻就写时刻；时长不做换算。"""
    parts = [label("day_part", r[k]) for k in ("startPart", "endPart") if r.get(k) is not None]
    part = None if not parts else parts[0] if len(set(parts)) == 1 else "–".join(parts)
    if r.get("resolvedStartLocal") and r.get("resolvedEndLocal"):
        times = f"{clock(r['resolvedStartLocal'])}–{clock(r['resolvedEndLocal'])}"
    elif r.get("startUtc") and r.get("endUtc"):
        times = f"{_hhmm(r['startUtc'])}–{_hhmm(r['endUtc'])}"
    else:
        times = None
    return " ".join(x for x in (part, times) if x) or None


def _state(status: str) -> str:
    if status == _PENDING:
        return "pending"
    return "ineffective" if status in _INEFFECTIVE else "effective"


def _request_row(kind: str, r: dict) -> dict:
    if kind == "补卡":
        start = end = _iso(r.get("date"))
        punch = _hhmm(r.get("punchTimeUtc"))
        head = _join("补卡", r.get("slotText"), f"补卡时刻 {punch}" if punch else None)
    else:
        start, end = _iso(r.get("dateFrom")), _iso(r.get("dateTo") or r.get("dateFrom"))
        name = f"请假（{label('leave_type', r.get('leaveType'))}）" if kind == "请假" else kind
        place = r.get("location") if kind == "外出" else r.get("destination") if kind == "出差" else None
        head = _join(name, _time_of_day(r) if start == end else None, r.get("statedText"), place)
    status = label("request_status", r.get("status"))
    hr_added = bool(r.get("correctionId"))
    reason, comment = _one_line(r.get("reason"), "事由"), _one_line(r.get("approvalComment"), "驳回意见")
    detail = _join(head, "HR 纠正补录" if hr_added else None, f"事由：{reason}" if reason else None,
                   # 企微的审批意见只有驳回时才是理由；通过的单照抄审批流程只会添乱
                   f"驳回意见：{comment}" if comment and status == _REJECTED else None)
    return {"date": start, "dateTo": end or start, "kind": kind, "detail": detail, "status": status,
            "state": _state(status), "hrAdded": hr_added, "_id": str(r.get("id") or "")}


def _correction_row(c: dict) -> dict:
    active = is_active_correction(c)
    confirm = is_confirm_correction(c)
    start = _iso(c.get("dateFrom"))
    if confirm:
        head = c.get("detail") or "确认无误"
    elif c.get("detail"):
        head = f"纠正：{c['detail']}"
    else:
        head = _join(f"纠正（{label('correction_kind', c.get('kind'))}）", clock(c.get("punchAtLocal")))
    reason = _one_line(c.get("reason"), "事由")
    # 系统撤销（revokedBy 为空）的理由是后端生成的整句，写明新旧判定，截断会丢掉「现在」那半句
    revoked = c.get("revokedReason") if confirm and not c.get("revokedBy") else _one_line(c.get("revokedReason"), "撤销原因")
    detail = _join(head, f"事由：{reason}" if reason else None, None if active or not revoked else f"撤销原因：{revoked}")
    return {"date": start, "dateTo": _iso(c.get("dateTo")) or start, "kind": "确认无误" if confirm else "纠正", "detail": detail,
            "status": "有效" if active else "已撤销", "state": "effective" if active else "ineffective", "hrAdded": False}


async def _fetch(api: HrcApi, token: str, kind: str, employee_id: str, date_from: str, date_to: str) -> list[dict]:
    if kind == "纠正":
        body = await api.list_corrections_by_employee(token, employee_id, date_from, date_to)
        return [_correction_row(c) for c in (body or {}).get("items") or []]
    return [_request_row(kind, r) for r in await api.list_requests(token, _ENDPOINT[kind], employee_id, date_from, date_to)]


def _days_text(days: float) -> str:
    return f"{round(days, 2):g}"


async def _period_view(api: HrcApi, token: str, code: str, employee_id: str):
    """周期视图只为取逐单计入明细；失败不影响单据本身，返回异常交给调用方按「没取到」处理。"""
    try:
        return await api.get_employee_period(token, code, employee_id)
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError) as err:
        return err


def _applied(view: dict) -> dict[str, dict[str, dict]]:
    """requestId → {日期: {minutes, days}}；同一天同一张单出现多次时累加，分钟为 0 的天不算计入。
    days 用后端给的 effectiveDays（与月报同口径的天数占比），半天假是 0.5 而不是 1；班次与打卡不符待处理的天月报不计，这里也不算。"""
    out: dict[str, dict[str, dict]] = {}
    for day in view.get("days") or []:
        if is_shift_mismatch_pending(day):
            continue
        for a in day.get("appliedRequests") or []:
            mins = a.get("effectiveMinutes") or 0
            if mins > 0:
                slot = out.setdefault(str(a["requestId"]), {}).setdefault(_iso(day.get("date")), {"minutes": 0, "days": 0.0})
                slot["minutes"] += mins
                slot["days"] += a.get("effectiveDays") or 0
    return out


def _uncalculated_dates(view: dict) -> set[str]:
    """还没核算的工作日；休息日、节假日本就没有核算结果，不算「还没核算」。"""
    return {_iso(d.get("date")) for d in view.get("days") or [] if d.get("kind") in (0, "ScheduledWorkday") and not d.get("calculated")}


def _calculated_dates(view: dict) -> set[str]:
    return {_iso(d.get("date")) for d in view.get("days") or [] if d.get("kind") in (0, "ScheduledWorkday") and d.get("calculated")}


def _shift_mismatch_pending_dates(view: dict) -> set[str]:
    return {_iso(d.get("date")) for d in view.get("days") or [] if is_shift_mismatch_pending(d)}


def _attach_shares(rows_by_kind: dict[str, list[dict]], view: dict) -> dict[str, dict]:
    """给已通过的时长类单据挂上计入本周期的部分，返回各类的合计；审批中、不生效的单核算不计，不挂。"""
    applied, waiting_dates, done_dates = _applied(view), _uncalculated_dates(view), _calculated_dates(view)
    mismatch_dates = _shift_mismatch_pending_dates(view)
    totals = {}
    for kind, rows in rows_by_kind.items():
        days, minutes, uncalculated, pending = 0.0, 0, 0, 0
        for r in rows:
            if r["state"] != "effective":
                continue
            per_day = applied.get(r["_id"], {})
            req_days = sum(v["days"] for v in per_day.values())
            req_minutes = sum(v["minutes"] for v in per_day.values())
            waiting = sum(r["date"] <= d <= r["dateTo"] for d in waiting_dates)
            calculated = sum(r["date"] <= d <= r["dateTo"] for d in done_dates)
            mismatched = sum(r["date"] <= d <= r["dateTo"] for d in mismatch_dates)
            r["inPeriod"] = {"days": sorted(per_day), "dayCount": round(req_days, 2), "minutes": req_minutes, "uncalculatedDays": waiting,
                             "shiftMismatchPendingDays": mismatched, "calculated": calculated > 0 or waiting == 0}
            days += req_days
            minutes += req_minutes
            uncalculated += waiting
            pending += mismatched
        totals[kind] = {"dayCount": round(days, 2), "minutes": minutes, "uncalculatedDays": uncalculated, "shiftMismatchPendingDays": pending}
    return totals


def _attach_adjustments(rows: list[dict], view: dict) -> int:
    """给被折算或时刻零碎的已通过单挂上逐日的原本分钟、采用分钟与原因，返回被折算的单数。原因只取后端给的 adjustment。"""
    by_request: dict[str, list[dict]] = {}
    for day in view.get("days") or []:
        for a in day.get("appliedRequests") or []:
            reason = describe_adjustment(a, kind_text(a))
            if reason:
                entry = {"date": _iso(day.get("date")), "rawMinutes": a.get("rawMinutes") or 0, "effectiveMinutes": a.get("effectiveMinutes") or 0, "reason": reason}
                if fragmented_only(a.get("adjustment")):
                    entry["fragmentedOnly"] = True
                by_request.setdefault(str(a["requestId"]), []).append(entry)
    adjusted = 0
    for r in rows:
        if r["state"] == "effective" and r["_id"] in by_request:
            r["adjustments"] = sorted(by_request[r["_id"]], key=lambda x: x["date"])
            adjusted += 1
    return adjusted


# 同一张单被折算的天数超过它就合并成一句，免得一张长假刷一屏
_LISTED_DAYS = 3


def _adjustment_lines(adjustments: list[dict]) -> list[str]:
    """同一原本分钟、采用分钟、原因的日子并成一行。"""
    groups: dict[tuple, list[str]] = {}
    for a in adjustments:
        groups.setdefault((a["effectiveMinutes"], a["rawMinutes"], a["reason"], a.get("fragmentedOnly", False)), []).append(a["date"])
    lines = []
    for (effective, raw, reason, only_fragmented), dates in groups.items():
        when = "、".join(_md(d) for d in dates) if len(dates) <= _LISTED_DAYS else f"共 {len(dates)} 天，原因同上"
        lines.append(annotation(effective, raw, reason, when, only_fragmented))
    return lines


def _share_line(code: str, share: dict) -> str:
    if not share["calculated"]:
        return f"其中计入 {code}：还没核算"
    dates = "、".join(_md(d) for d in share["days"]) or "无"
    line = f"其中计入 {code}：{dates}，共 {_days_text(share['dayCount'])} 天（{minutes(share['minutes'])}）"
    line += f"（另有 {share['uncalculatedDays']} 天还没核算）" if share["uncalculatedDays"] else ""
    return line + _mismatch_note(share)


def _mismatch_note(share: dict) -> str:
    n = share.get("shiftMismatchPendingDays") or 0
    return f"（另有 {n} 天班次不符待处理，未计入）" if n else ""


async def _fetch_all(api: HrcApi, token: str, kinds: list[str], employee_id: str, date_from: str, date_to: str) -> list:
    """按 kinds 取数，结果与 kinds 一一对应；纠正与确认无误共用一次请求，失败时两类一起失败。"""
    fetch_kinds = [k for k in kinds if k not in _CORRECTION_KINDS]
    if any(k in _CORRECTION_KINDS for k in kinds):
        fetch_kinds.append("纠正")
    fetched = dict(zip(fetch_kinds, await asyncio.gather(
        *(_fetch(api, token, k, employee_id, date_from, date_to) for k in fetch_kinds), return_exceptions=True)))
    out = []
    for kind in kinds:
        result = fetched["纠正" if kind in _CORRECTION_KINDS else kind]
        if isinstance(result, list) and kind in _CORRECTION_KINDS:
            result = [r for r in result if r["kind"] == kind]
        out.append(result)
    return out


def _reason(err: BaseException) -> str:
    if isinstance(err, Forbidden):
        return "没有查看权限"
    if isinstance(err, BackendError):
        return err.message
    return "暂时连不上后端"


def _count_text(kind: str, c: dict, code: str, share: dict | None) -> str:
    unit = _UNIT[kind]
    notes = [f"其中 {c['hrAdded']} {unit}为 HR 纠正补录" if c["hrAdded"] else None,
             f"{c['ineffective']} {unit}不生效" if c["ineffective"] else None,
             f"{c['pending']} {unit}审批中、通过并重新导入前不计入" if c["pending"] else None]
    notes = [n for n in notes if n]
    text = f"{kind} {c['total']} {unit}" + (f"（{'，'.join(notes)}）" if notes else "")
    return text + (f"，计入 {code} 共 {_days_text(share['dayCount'])} 天（{minutes(share['minutes'])}）{_mismatch_note(share)}" if share else "")


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    query = str(arguments.get("employee", "")).strip()
    code = str(arguments.get("period", "")).strip()
    wanted = arguments.get("kinds") or list(_KINDS)
    if isinstance(wanted, str):
        wanted = [wanted]
    unknown = [k for k in wanted if k not in _KINDS]
    if unknown:
        return ToolOutcome(f"kinds 只能是{'、'.join(_KINDS)}，不认识：{'、'.join(map(str, unknown))}。", {"period": code}, is_error=True)
    kinds = [k for k in _KINDS if k in wanted]

    try:
        emp = await resolve_employee(api, token, query)
    except ResolveError as err:
        return ToolOutcome(str(err), {"period": code}, is_error=True)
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
    date_from, date_to = _iso(period["dateFrom"]), _iso(period["dateTo"])

    wants_share = any(k in _DURATION_KINDS for k in kinds)
    results, view = await asyncio.gather(
        _fetch_all(api, token, kinds, emp["id"], date_from, date_to),
        _period_view(api, token, code, emp["id"]) if wants_share else asyncio.sleep(0))
    rows: list[dict] = []
    counts: dict[str, dict] = {}
    failed: dict[str, str] = {}
    for kind, result in zip(kinds, results):
        if isinstance(result, Unauthorized):
            raise result
        if isinstance(result, (BackendError, httpx.HTTPError)):
            failed[kind] = _reason(result)
            continue
        if isinstance(result, BaseException):
            raise result
        for r in result:
            if kind not in _CORRECTION_KINDS and (r["date"] < date_from or r["dateTo"] > date_to):
                r["crossPeriod"] = True
                r["detail"] += " · 跨周期，时长为整张单"
        rows.extend(result)
        counts[kind] = {"total": len(result), "ineffective": sum(r["state"] == "ineffective" for r in result),
                        "pending": sum(r["state"] == "pending" for r in result), "hrAdded": sum(r["hrAdded"] for r in result)}
    share_missing = wants_share and isinstance(view, BaseException)
    totals: dict[str, dict] = {}
    adjusted = 0
    if wants_share and not share_missing:
        totals = _attach_shares({k: [r for r in rows if r["kind"] == k] for k in _DURATION_KINDS if k in counts}, view)
        adjusted = _attach_adjustments([r for r in rows if r["kind"] in _DURATION_KINDS], view)
    for r in rows:
        r.pop("_id", None)
    rows.sort(key=lambda r: (r["date"], _KINDS.index(r["kind"])))

    who = _account(emp) or emp.get("name") or query
    scope = "" if len(kinds) == len(_KINDS) else f"（只看{'、'.join(kinds)}）"
    echo = f"{who} / {code}（{date_from} 至 {date_to}）的单据与纠正{scope}"
    structured = {"employee": who, "period": code, "counts": counts, "items": rows, "failed": list(failed)}
    if totals:
        structured["inPeriod"] = totals
    if adjusted:
        structured["adjustedCount"] = adjusted
    missing = "；".join(f"{k}没取到：{why}" for k, why in failed.items())

    if not counts:
        return ToolOutcome(four_parts(echo, "全部没取到，这次查不出时间线。", missing + "。", "稍后再问一次。"), structured, is_error=True)

    present = [_count_text(k, counts[k], code, totals.get(k)) for k in kinds if counts.get(k, {}).get("total")]
    if present:
        conclusion = "；".join(present) + "。"
        if share_missing and any(counts.get(k, {}).get("total") for k in _DURATION_KINDS):
            conclusion += "计入本周期的天数没取到，请假、外出、出差只能按单据原文看。"
        elif any(totals.get(k, {}).get("uncalculatedDays") and counts.get(k, {}).get("total") for k in _DURATION_KINDS):
            conclusion += "部分日子还没核算，计入数会在核算后变化。"
        if any(totals.get(k, {}).get("shiftMismatchPendingDays") for k in _DURATION_KINDS):
            conclusion += "班次与打卡不符待处理的天不计入，改排班或确认无误后才计入。"
    elif failed:
        conclusion = f"取到的{'、'.join(counts)}里没有记录。"
    else:
        conclusion = "这个周期没有单据和纠正记录。" if not scope else f"这个周期没有{'、'.join(counts)}记录。"
    if adjusted:
        conclusion += f"其中 {adjusted} 张被折算或时刻零碎，见标注。"
    if failed:
        conclusion += f"不含没取到的类（{'、'.join(failed)}），这几类不按 0 算。"

    lines = []
    for r in rows:
        lines.append(f"  - [{r['status']}·{_STATE_TEXT[r['state']]}] {_span(r)} {r['detail']}")
        if "inPeriod" in r and (r.get("crossPeriod") or r["inPeriod"]["shiftMismatchPendingDays"]):
            lines.append("      " + _share_line(code, r["inPeriod"]))
        lines.extend("      " + line for line in _adjustment_lines(r.get("adjustments") or []))
    basis = "\n".join(["按开始日期排，同日单据在前、纠正在后；时长照单据原文，核算只算已通过的单：", *lines] if lines else [f"{date_from} 至 {date_to} 内没有记录。"])
    if missing:
        basis += f"\n{missing}。"
    return ToolOutcome(four_parts(echo, conclusion, basis, NEXT_STEP), structured)


SPEC = ToolSpec(name="hrc_list_employee_records", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Requests", handler=run)
