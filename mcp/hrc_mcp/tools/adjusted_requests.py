import httpx

from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..changes.resolve import ResolveError
from ..changes.resolve import department as resolve_department
from ..days import minutes
from ..labels import label, options, reverse
from ..requests_check import (CONTIGUOUS_MINIMUM, FRAGMENTED_TIME, MINIMUM, MINIMUM_LIMITED, ROUNDING, describe_adjustment, fragmented_only, fragmented_only_line, kind_text, md,
                              reasons_of)
from ..text import four_parts
from . import ToolOutcome, ToolSpec

DESCRIPTION = (
    "某个周期里全员需要核对的假勤，分两类：被申请口径改过时长的单（系统计入的分钟与单据在班内的分钟不一样，起步、取整、相连合算，如请假 30 分钟按 1 小时计），"
    "和时刻零碎的请假（开始或结束时刻落在班内，却不在整点、半点或班次分界上，如 10:00～11:05 这种单，零碎本身不改分钟，不足起步的仍按起步计）。按人分组，逐日列出班内时长、系统计入时长与原因。"
    "原因来自后端按核算同一份口径推出的结果，这里只转述；只含已核算的日子，封账周期照查。"
    "HR 问「这个月哪些假勤被起步 / 取整改过」，或问「不是整数的请假」「零碎请假」「10:00～11:05 这种单」要全员排查时用它；可用 category 只看「折算」或「时刻零碎」，可用 department 只看某个部门（含下级）。"
    "问某个人的单据（含被折算与零碎的标注）用 hrc_list_employee_records，问某人某天为什么这么计用 hrc_explain_day，不要用本工具；也不要用它判断口径是否合理或改口径（口径是配置，看 hrc_describe_config 的申请口径）。"
)
INPUT_SCHEMA = {"type": "object", "properties": {
    "period": {"type": "string", "description": "周期编码，如 2026-09"},
    "department": {"type": "string", "description": "只看某个部门（含下级），按名字或完整路径"},
    "category": {"type": "string", "enum": ["折算", "时刻零碎"], "description": "只看一类：折算（被起步、取整、相连合算改过时长）或时刻零碎；不填两类都看"}},
    "required": ["period"]}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "period": {"type": "string"}, "outcome": {"type": "string"},
    "personCount": {"type": "integer"}, "requestCount": {"type": "integer", "description": "被折算或时刻零碎的单数，同一张单多天被折算只算一张"},
    "dayCount": {"type": "integer", "description": "天次：单按天折算，一张单被折算或时刻零碎几天算几次"},
    "byReason": {"type": "object", "description": "原因名 → 单数（起步、取整、相连合算、时刻零碎等）；一张单有几种原因就各算一次"},
    "people": {"type": "array", "description": "按人分组", "items": {"type": "object", "properties": {
        "account": {"type": "string"}, "department": {"type": "string"},
        "items": {"type": "array", "items": {"type": "object", "properties": {
            "date": {"type": "string"}, "requestId": {"type": "string"}, "kind": {"type": "string"}, "rawMinutes": {"type": "integer"},
            "effectiveMinutes": {"type": "integer"}, "reason": {"type": "string"},
            "fragmentedOnly": {"type": "boolean", "description": "只有时刻零碎这一条原因，分钟没有被改；其余行没有这个字段"}}}}}}}}}

NEXT_STEP = ("要看某人全部单据 → hrc_list_employee_records；口径本身是否合理属于配置，看 hrc_describe_config 的申请口径"
             "（改口径要先 hrc_preview_change）。时刻零碎本身只是提示，不改分钟。")

SCOPE_NOTE = "只含已核算的日子；申请口径改过后要重算才会反映"

# 分页大小与后端列表接口的上限一致；这是技术参数，不是业务口径
_PAGE = 1000
# 翻页的安全阀：后端总数异常或分页不前进时不至于死循环
_MAX_PAGES = 100


def _iso(value) -> str:
    return str(value or "")[:10]


async def _fetch_all(api: HrcApi, token: str, code: str, department_id: str | None, category: int | None) -> tuple[list[dict], bool]:
    """翻页取全；返回 (明细, 是否取全)。"""
    items: list[dict] = []
    for _ in range(_MAX_PAGES):
        body = await api.list_adjusted_requests(token, code, department_id=department_id, category=category, skip=len(items), max_results=_PAGE)
        page = (body or {}).get("items") or []
        items.extend(page)
        if not page or len(items) >= ((body or {}).get("totalCount") or 0):
            return items, True
    return items, False


def _row(it: dict) -> dict:
    row = {"date": _iso(it.get("date")), "requestId": str(it.get("requestId") or ""), "kind": kind_text(it),
           "rawMinutes": it.get("rawMinutes") or 0, "effectiveMinutes": it.get("effectiveMinutes") or 0,
           "reason": describe_adjustment(it, kind_text(it)) or ""}
    if fragmented_only(it.get("adjustment")):
        row["fragmentedOnly"] = True
    return row


def _summary(items: list[dict]) -> tuple[dict[str, int], int]:
    """按原因归类的单数与总单数。起步受限算在它所属的起步那一类（相连合算时随相连合算，不再另算起步）；一张单跨多天、原因不同时各归各的类。"""
    requests: dict[str, set[str]] = {}
    for it in items:
        reasons = reasons_of(it.get("adjustment"))
        for reason in reasons:
            if reason == MINIMUM_LIMITED and CONTIGUOUS_MINIMUM in reasons:
                continue
            name = label("request_adjustment_reason", MINIMUM if reason == MINIMUM_LIMITED else reason)
            requests.setdefault(name, set()).add(str(it.get("requestId")))
    return {k: len(v) for k, v in requests.items()}, len({str(it.get("requestId")) for it in items})


def _conclusion(code: str, people: int, requests: int, day_count: int, by_reason: dict[str, int]) -> str:
    """为 0 的类别不写；时刻零碎排在最后。"""
    fragmented = label("request_adjustment_reason", FRAGMENTED_TIME)
    first = [label("request_adjustment_reason", r) for r in (MINIMUM, ROUNDING)]
    ordered = first + [n for n in by_reason if n not in first and n != fragmented] + [fragmented]
    parts = [f"{name} {by_reason[name]}" for name in ordered if by_reason.get(name)]
    return f"{code} 有 {people} 人 {requests} 张单（{day_count} 天次）要核对：{'、'.join(parts)}。"


def _line(r: dict) -> str:
    if r.get("fragmentedOnly"):
        return f"  - {md(r['date'])} {r['kind']} {fragmented_only_line(r['effectiveMinutes'], r['reason'])}"
    return f"  - {md(r['date'])} {r['kind']} 单据班内时长 {minutes(r['rawMinutes'])} → 系统 {minutes(r['effectiveMinutes'])}（{r['reason']}）"


_SCOPE_TEXT = {None: "被折算或时刻零碎的假勤", "折算": "被折算的假勤", "时刻零碎": "时刻零碎的请假"}


def _empty(category_name: str | None) -> str:
    return f"这个周期没有{_SCOPE_TEXT[category_name]}。"


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    code = str(arguments.get("period", "")).strip()
    category_name = str(arguments.get("category") or "").strip() or None
    category = None
    if category_name:
        try:
            category = reverse("adjusted_category", category_name)
        except KeyError:
            return ToolOutcome(f"类别「{category_name}」不认识，可选：{'、'.join(options('adjusted_category'))}。不填就两类都看。", {"period": code, "outcome": "unresolved"}, is_error=True)
    dept_id, dept_text = None, ""
    dept_name = str(arguments.get("department") or "").strip()
    if dept_name:
        try:
            dept = await resolve_department(api, token, dept_name)
        except ResolveError as err:
            return ToolOutcome(str(err), {"period": code, "outcome": "unresolved"}, is_error=True)
        dept_id, dept_text = dept["id"], f" / 部门 {dept.get('path') or dept.get('name')}（含下级）"
    echo = f"{code}{dept_text} {_SCOPE_TEXT[category_name]}"
    try:
        items, complete = await _fetch_all(api, token, code, dept_id, category)
    except Unauthorized:
        raise
    except Forbidden:
        return ToolOutcome("没有查看周期的权限，请找管理员开通。", {"period": code, "outcome": "forbidden"}, is_error=True)
    except BackendError as err:
        if err.status == 404:
            return ToolOutcome(f"没有找到周期 {code}，请确认周期编码（如 2026-09）。", {"period": code, "outcome": "no_period"}, is_error=True)
        return ToolOutcome(f"查询没有完成：{err.message}（周期 {code}）", {"period": code, "outcome": "error"}, is_error=True)
    except httpx.HTTPError:
        return ToolOutcome("暂时连不上后端，没能读到被折算或时刻零碎的假勤，稍后再试。", {"period": code, "outcome": "error"}, is_error=True)

    note = "" if complete else "单子太多，没有取全，下面的人数与单数偏少。"
    if not items:
        return ToolOutcome(four_parts(echo, _empty(category_name), f"后端按已核算的日子查过。{SCOPE_NOTE}。", NEXT_STEP),
                           {"period": code, "outcome": "none", "personCount": 0, "requestCount": 0, "dayCount": 0, "byReason": {}, "people": []})

    grouped: dict[str, dict] = {}
    for it in items:
        who = grouped.setdefault(str(it.get("employeeId")), {"account": it.get("weComAccount") or it.get("employeeName") or "",
                                                              "department": it.get("departmentName") or "", "items": []})
        who["items"].append(_row(it))
    people = sorted(grouped.values(), key=lambda g: g["account"])
    for g in people:
        g["items"].sort(key=lambda r: r["date"])
    by_reason, request_count = _summary(items)
    structured = {"period": code, "outcome": "found", "personCount": len(people), "requestCount": request_count, "dayCount": len(items),
                  "byReason": by_reason, "people": people}
    lines = []
    for g in people:
        lines.append(f"{g['account']}" + (f"（{g['department']}）" if g["department"] else "") + "：")
        lines.extend(_line(r) for r in g["items"])
    conclusion = _conclusion(code, len(people), request_count, len(items), by_reason) + note
    basis = (f"{SCOPE_NOTE}。按企微账号排，同一人按日期排；原因取后端按核算同一份口径推出的结果：\n" + "\n".join(lines))
    return ToolOutcome(four_parts(echo, conclusion, basis, NEXT_STEP), structured)


SPEC = ToolSpec(name="hrc_list_adjusted_requests", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Periods", handler=run)
