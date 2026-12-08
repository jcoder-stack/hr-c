import asyncio

import httpx

from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..text import four_parts
from . import ToolOutcome, ToolSpec
from .employee_records import _ENDPOINT, _iso, _join, _md, _one_line, _request_row

DESCRIPTION = (
    "某个周期里全员还在企微审批中的请假、外出、出差、补卡单，按人分组，逐张列出日期、类型、单据时长或补卡时刻、事由与审批意见（审批流程原文，看得出卡在谁那里）。"
    "审批中的单不参与核算，通过并重新导入后才计入；月结前 HR 要催审批人处理。"
    "只算审批中：已驳回的不列（员工常在驳回后重提一张并通过，列出来会让人以为还缺单），已撤销的也不列。"
    "HR 问「这个月哪些人的假勤还在审批」「还有哪些单没批完」时用它，可用 kinds 只看某几类。"
    "问某个人的单据（含已驳回、已撤销）用 hrc_list_employee_records，问某人某天怎么算的用 hrc_explain_day，不要用本工具；也不要用它找被驳回的单。"
)

_KINDS = ("请假", "外出", "出差", "补卡")

INPUT_SCHEMA = {"type": "object", "properties": {
    "period": {"type": "string", "description": "周期编码，如 2026-10"},
    "kinds": {"anyOf": [{"type": "array", "items": {"type": "string", "enum": list(_KINDS)}}, {"type": "string", "enum": list(_KINDS)}],
              "description": "只看这几类；不传为四类都看，只看一类时也可直接给类名"}},
    "required": ["period"]}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "period": {"type": "string"}, "outcome": {"type": "string"},
    "personCount": {"type": "integer"}, "requestCount": {"type": "integer"},
    "byKind": {"type": "object", "description": "类型 → 审批中的单数；为 0 的类不给"},
    "people": {"type": "array", "description": "按企微账号排", "items": {"type": "object", "properties": {
        "account": {"type": "string"},
        "items": {"type": "array", "items": {"type": "object", "properties": {
            "kind": {"type": "string"}, "dateFrom": {"type": "string"}, "dateTo": {"type": "string"},
            "detail": {"type": "string"}, "approvalComment": {"type": "string"}}}}}}}}}

# 企微「待审批」状态在后端的取值
_PENDING = 2

SCOPE_NOTE = "只算企微里还在审批中的单，已驳回、已撤销不算；审批中的单不参与核算"
NEXT_STEP = ("催审批人处理，通过后重新导入申请才计入核算。要看某人那几天怎么算的用 hrc_explain_day，"
             "要看某人全部单据（含已驳回、已撤销）用 hrc_list_employee_records。")


def _kinds(arguments: dict) -> tuple[str, ...] | None:
    raw = arguments.get("kinds")
    if not raw:
        return _KINDS
    picked = [raw] if isinstance(raw, str) else list(raw)
    if any(k not in _KINDS for k in picked):
        return None
    return tuple(k for k in _KINDS if k in picked)


def _row(kind: str, r: dict) -> dict:
    base = _request_row(kind, r)
    row = {"kind": kind, "dateFrom": base["date"], "dateTo": base["dateTo"], "detail": base["detail"]}
    comment = _one_line(r.get("approvalComment"), "审批意见")
    if comment:
        row["approvalComment"] = comment
    return row


def _line(row: dict) -> str:
    when = _md(row["dateFrom"]) if row["dateTo"] == row["dateFrom"] else f"{_md(row['dateFrom'])}～{_md(row['dateTo'])}"
    comment = f"审批意见：{row['approvalComment']}" if row.get("approvalComment") else None
    return f"  - {when} {_join(row['detail'], comment)}"


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    code = str(arguments.get("period", "")).strip()
    kinds = _kinds(arguments)
    if kinds is None:
        return ToolOutcome(f"类型不认识，可选：{'、'.join(_KINDS)}。不填就四类都看。", {"period": code, "outcome": "unresolved"}, is_error=True)
    echo = f"{code} 审批中的" + ("假勤" if kinds == _KINDS else "、".join(kinds))
    try:
        period = await api.get_period(token, code)
        date_from, date_to = _iso(period.get("dateFrom")), _iso(period.get("dateTo"))
        lists = await asyncio.gather(*(api.list_requests(token, _ENDPOINT[k], None, date_from, date_to, status=_PENDING) for k in kinds))
    except Unauthorized:
        raise
    except Forbidden:
        return ToolOutcome("没有查看申请单的权限，请找管理员开通。", {"period": code, "outcome": "forbidden"}, is_error=True)
    except BackendError as err:
        if err.status == 404:
            return ToolOutcome(f"没有找到周期 {code}，请确认周期编码（如 2026-10）。", {"period": code, "outcome": "no_period"}, is_error=True)
        return ToolOutcome(f"查询没有完成：{err.message}（周期 {code}）", {"period": code, "outcome": "error"}, is_error=True)
    except httpx.HTTPError:
        return ToolOutcome("暂时连不上后端，没能读到审批中的假勤，稍后再试。", {"period": code, "outcome": "error"}, is_error=True)

    grouped: dict[str, dict] = {}
    by_kind: dict[str, int] = {}
    for kind, items in zip(kinds, lists):
        for r in items:
            who = grouped.setdefault(str(r.get("employeeId")), {"account": r.get("weComAccount") or "（无企微账号）", "items": []})
            who["items"].append(_row(kind, r))
            by_kind[kind] = by_kind.get(kind, 0) + 1
    request_count = sum(by_kind.values())
    basis_head = f"{SCOPE_NOTE}；范围是与周期 {date_from} 至 {date_to} 有交集的单"
    if not request_count:
        return ToolOutcome(four_parts(echo, "这个周期没有审批中的假勤。", f"{basis_head}。", NEXT_STEP),
                           {"period": code, "outcome": "none", "personCount": 0, "requestCount": 0, "byKind": {}, "people": []})

    people = sorted(grouped.values(), key=lambda g: g["account"])
    for g in people:
        g["items"].sort(key=lambda row: (row["dateFrom"], _KINDS.index(row["kind"])))
    lines = []
    for g in people:
        lines.append(f"{g['account']}：")
        lines.extend(_line(row) for row in g["items"])
    parts = "、".join(f"{k} {by_kind[k]}" for k in _KINDS if by_kind.get(k))
    conclusion = f"{code} 有 {len(people)} 人 {request_count} 张单还在企微审批中：{parts}。"
    basis = f"{basis_head}。按企微账号排，同一人按日期排：\n" + "\n".join(lines)
    structured = {"period": code, "outcome": "found", "personCount": len(people), "requestCount": request_count, "byKind": by_kind, "people": people}
    return ToolOutcome(four_parts(echo, conclusion, basis, NEXT_STEP), structured)


SPEC = ToolSpec(name="hrc_list_pending_requests", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Requests", handler=run)
