import asyncio
import json
import re
from collections import defaultdict
from dataclasses import dataclass
from datetime import date, datetime, timezone

from ..backend import BackendError, HrcApi
from ..changes.resolve import ResolveError
from ..changes.resolve import department as resolve_department
from ..changes.resolve import employee as resolve_employee
from ..changes.resolve import group as resolve_group
from ..days import (
    FLAGS,
    TENANT_TZ,
    earliest_makeup_deadline,
    flags,
    has,
    minutes,
    parse_makeup_deadline,
)
from ..labels import label, reverse
from ..periods import (
    _period_ended,
    _period_started,
    completeness_text,
    data_completeness,
    parse_periods,
    stale_note,
    stale_note_text,
)
from ..text import CONFIRM_HINT, four_parts
from . import ToolOutcome, ToolSpec
from .evidence_common import REQUEST_KINDS, all_requests, attempt, who
from .find_employee import _account, _departments

# 中文 ↔ 后端枚举名，两个方向都从 days.FLAGS 派生，避免两处各写一份
TYPE_BY_LABEL = {zh: en for _, en, zh in FLAGS}
STATUS_BY_LABEL = {"可补": "Open", "已过期": "Expired"}

# 汇总行 / 按类型计数的显示顺序；只决定显示，不代表轻重，也不作为排序依据
ROW_TYPES = [("absentDays", "旷工"), ("lateDays", "迟到"), ("earlyLeaveDays", "早退"),
             ("missingCheckInDays", "缺上班卡"), ("missingCheckOutDays", "缺下班卡"), ("shiftMismatchDays", "班次与打卡不符")]

OVERLAP_NOTE = "一天可命中多种，各类之和会大于总天数"
PERIOD_RE = re.compile(r"^\d{4}-\d{2}$")
# 一次最多取回的行数；hrc_list_todos 按同一上限取每个周期的可补异常
MAX_LIMIT = 200
# 技术常量：概况翻页取全量时每页条数，等于后端列表接口的单页上限
OVERVIEW_PAGE = 1000
# 技术常量：概况里列几个异常最集中的日期
TOP_DATES = 3
# 技术常量：按类型分组时每类列几个人
TYPE_GROUP_ROWS = 5
# 单次结果的字数预算：文字加结构化 JSON
RESULT_BUDGET = 25000
FIELD_BY_TYPE = {TYPE_BY_LABEL[zh]: field for field, zh in ROW_TYPES}

DESCRIPTION = (
    "某个月谁有考勤异常（旷工 / 迟到 / 早退 / 缺卡）。结论先给同样筛选范围的全量概况（人数天数、按类型、复核进度、补卡状态、异常最集中的日子），不受行数上限影响；"
    "没指定 view / types / status / employee 时按复核流程展开：周期已结束按类型分组，每类按这一类的天数列前几人；"
    "周期没结束且还有能补卡的天，先列这些天、按补卡截止从早到晚。"
    "view=employees 一人一行、未复核多的在前，只点名一种类型时按这一类的天数排；view=days 逐日并带补卡时限。"
    "可按部门 / 考勤组 / 类型 / 是否已复核筛；点名类型时每人的数字只算这几类的天，另给此人本月全部。行多放不下时只列前面的，hrc_export 能导出全公司整月的完整清单（不按这里的筛选）。"
    "不要用它看配置问题（用 hrc_list_setup_issues）或某天的原因（用 hrc_explain_day）。"
    "某个人的异常归类与还能不能补卡用 hrc_classify_employee_issues；要分析某个人异常的原因用 hrc_get_employee_evidence。"
)

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "period": {"type": "string", "description": "周期编码，如 2026-08"},
        "view": {"type": "string", "enum": ["employees", "days"], "description": "employees：一人一行汇总；days：逐日一行，带补卡时限。不传时按复核流程展开（见工具说明）"},
        "department": {"type": "string", "description": "按部门筛，名字或路径，含下级"},
        "group": {"type": "string", "description": "按考勤组筛，名字"},
        "types": {"type": "array", "items": {"type": "string"}, "description": "只看这些类型：旷工 / 迟到 / 早退 / 缺上班卡 / 缺下班卡"},
        "reviewed": {"type": "boolean", "description": "只看已复核或未复核的天"},
        "status": {"type": "string", "enum": ["可补", "已过期"], "description": "只在 view=days 有效：补卡是否还来得及"},
        "employee": {"type": "string", "description": "只在 view=days 有效：只看这个人，姓名或企微账号"},
        "limit": {"type": "integer", "description": "最多返回多少行，默认 50，上限 200"},
    },
    "required": ["period"],
}

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "outcome": {"type": "string"},
        "period": {"type": "string"},
        "view": {"type": "string"},
        "layout": {"type": "string", "enum": ["byType", "makeup", "employees", "days"], "description": (
            "这次怎么展开：byType 按类型分组（见 byTypeGroups）；makeup 只列还能补卡的天、按截止从早到晚；employees 一人一行；days 逐日一行")},
        "filters": {"type": "object", "description": "生效的筛选，写法与回显一致：department 部门路径、group 考勤组名、employee「姓名（账号）」、types 中文类型、reviewed、status 中文补卡状态；没筛为 null"},
        "sameMakeup": {"type": ["string", "null"], "description": "只看某个人（employee）时：各天补卡状态相同就写在这里（可补 / 已过期 / 未设时限），行里不再逐行给；不同为 null"},
        "overview": {"type": ["object", "null"], "description": (
            "同样筛选范围的全量概况，不受行数上限影响：people、days、byType（各类型的 people 与 days，一天可命中多种）、"
            "review（不按是否复核筛时的 unreviewedPeople、unreviewedDays、correctedDays、confirmedDays）、"
            "makeup（open 可补天数、openEarliest 最早截止〔租户时间〕、expired 已过期、noDeadline 未设时限）、"
            "topDates（异常最集中的几天：date、people、mainType）、pendingRequests（审批中单据覆盖的 people、days）、dataCompleteness；"
            "每项没取到为 null。只看某个人（employee）时整个为 null")},
        "totalCount": {"type": "integer", "description": "符合全部筛选的人数（byType、employees）或天数（makeup、days）"},
        "returned": {"type": "integer", "description": "这次列出的行数；byType 是各类列出的人数之和"},
        "items": {"type": "array", "items": {"type": "object"}, "description": (
            "makeup / days：一天一行（date、name、account、department、types、各类分钟、makeup、makeupDeadline〔租户时间〕、review）；"
            "只看某个人时人已在回显里，一天一行只有 date、types、各类分钟、review，补卡状态各天不同时才有 makeup、makeupDeadline；"
            "employees：一人一行（name、account、department、group、issueDays、correctedDays、confirmedDays、unreviewedDays、byType）；"
            "点名了类型时 issueDays、unreviewedDays 只算这几类的天，另给 monthIssueDays、monthUnreviewedDays 此人本月全部（没取到为 null），"
            "点名多类时 byType 只列这几类；byType 时为空")},
        "byTypeGroups": {"type": ["array", "null"], "items": {"type": "object"}, "description": (
            "layout=byType 时每类一组：type、people、days、rows（name、account、department、group、days 这一类的天数、unreviewedDays 此人本月未复核天数）、more 没列出的人数；"
            "带是否复核筛选时，days 是筛出那些人这一类的全部天")},
        "truncated": {"type": ["object", "null"], "description": "没列全时：rows 没列出的行数，budget 为 true 表示单次结果放不下才少列；列全为 null"},
    },
}

NEXT_STEP = (
    "某个人为什么 → hrc_explain_day；某个人这个月的归类与待办 → hrc_classify_employee_issues；"
    "没分配考勤组、缺排班这类配置问题不在这里，用 hrc_list_setup_issues。"
    "有异常时可以问 HR 要不要分析可能的原因（推测），要的话全公司或部门用 hrc_get_anomaly_landscape，某个人用 hrc_get_employee_evidence。"
)
NEXT_PERSON = "看某人全部异常：employee + view=days，或 hrc_get_employee_period。"
NEXT_STEP_WITH_ISSUES = NEXT_PERSON + NEXT_STEP + " " + CONFIRM_HINT
def _export_hint(arguments: dict) -> str:
    """导出带同样的筛选，hint 里把当前筛选写成调用参数，免得 HR 以为导出的是全公司。"""
    parts = []
    for key in ("department", "group"):
        if (arguments.get(key) or "").strip():
            parts.append(f"{key}={arguments[key].strip()}")
    if arguments.get("types"):
        parts.append("types=" + "、".join(arguments["types"]))
    if arguments.get("reviewed") is not None:
        parts.append(f"reviewed={'true' if arguments['reviewed'] else 'false'}")
    if arguments.get("status"):
        parts.append(f"status={arguments['status']}")
    if arguments.get("employee"):
        parts.append(f"employee={arguments['employee']}")
    scope = "（kind=异常，带上 " + " / ".join(parts) + "）" if parts else "（kind=异常）"
    return f" 完整清单用 hrc_export 按同样的筛选导出 Excel{scope}；也可以缩小部门或类型再看。"


async def _period_range(api: HrcApi, token: str, code: str) -> tuple[str, str] | None:
    period = next((p for p in parse_periods(await api.list_periods(token)) if p.code == code), None)
    return (period.date_from.isoformat(), period.date_to.isoformat()) if period else None


def _person_row(p: dict) -> dict:
    """结构化的一人一行：只留文字用到的字段，不给 Guid 与数字枚举。"""
    confirmed = p.get("confirmedDays") or 0
    return {"name": p.get("employeeName"), "account": p.get("weComAccount"), "department": p.get("departmentName"),
            "group": p.get("attendanceGroupName"), "issueDays": p.get("issueDays") or 0,
            "correctedDays": max((p.get("reviewedDays") or 0) - confirmed, 0), "confirmedDays": confirmed,
            "unreviewedDays": p.get("unreviewedDays") or 0,
            "byType": {zh: n for field, zh in ROW_TYPES if (n := p.get(field))}}


def _typed_person_row(p: dict, types_zh: list[str], month: dict[str, dict] | None) -> dict:
    """点名了类型时的一人一行：issueDays、unreviewedDays 只算这几类的天，monthIssueDays、monthUnreviewedDays 是此人本月全部（没取到为 None）。"""
    whole = (month or {}).get(p.get("employeeId")) or {}
    row = {"name": p.get("employeeName"), "account": p.get("weComAccount"), "department": p.get("departmentName"),
           "group": p.get("attendanceGroupName"), "issueDays": p.get("issueDays") or 0, "unreviewedDays": p.get("unreviewedDays") or 0,
           "monthIssueDays": None if month is None else whole.get("issueDays") or 0,
           "monthUnreviewedDays": None if month is None else whole.get("unreviewedDays") or 0}
    if len(types_zh) > 1:
        row["byType"] = {zh: n for field, zh in ROW_TYPES if zh in types_zh and (n := p.get(field))}
    return row


def _cell(value) -> str:
    """表格单元格：「|」会被当成列分隔、换行会断开整行，都要转义。"""
    text = "—" if value is None or value == "" else str(value)
    return text.replace("|", "\\|").replace("\r\n", " ").replace("\n", " ").replace("\r", " ")


def _people_table(rows: list[list], columns: list[str]) -> str:
    """Markdown 表：表头、分隔行、每行一人。前后空行不能省：前面没有，部分渲染器不认表；后面没有，下一行文字会被吞成表的一行。"""
    lines = ["| " + " | ".join(map(_cell, columns)) + " |", "|" + "---|" * len(columns)]
    lines += ["| " + " | ".join(map(_cell, r)) + " |" for r in rows]
    return "\n" + "\n".join(lines) + "\n"


def _kinds_text(by_type: dict) -> str:
    return "、".join(f"{zh} {n} 天" for zh, n in by_type.items())


def _employees_table(items: list[dict], types_zh: list[str]) -> str:
    head = ["姓名（账号）", "部门", "考勤组"]
    if not types_zh:
        return _people_table([[who(r["name"], r["account"]), r["department"] or "无部门", r["group"] or "无考勤组", r["issueDays"],
                               r["correctedDays"], r["confirmedDays"], r["unreviewedDays"], _kinds_text(r["byType"])] for r in items],
                             [*head, "异常天数", "已纠正", "确认无误", "未复核", "分类型"])
    named = f"{types_zh[0]}天数" if len(types_zh) == 1 else f"{'、'.join(types_zh)}共天数"
    split = len(types_zh) > 1
    rows = []
    for r in items:
        month = ["没取到", "没取到"] if r["monthIssueDays"] is None else [r["monthIssueDays"], r["monthUnreviewedDays"]]
        rows.append([who(r["name"], r["account"]), r["department"] or "无部门", r["group"] or "无考勤组", r["issueDays"], r["unreviewedDays"],
                     *([_kinds_text(r.get("byType") or {})] if split else []), *month])
    return _people_table(rows, [*head, named, "其中未复核", *(["分类型"] if split else []), "本月全部异常", "本月未复核"])


def _type_row(p: dict, field: str) -> dict:
    return {"name": p.get("employeeName"), "account": p.get("weComAccount"), "department": p.get("departmentName"),
            "group": p.get("attendanceGroupName"), "days": p.get(field) or 0, "unreviewedDays": p.get("unreviewedDays") or 0}


def _unreviewed_by_type(days: list[dict] | None) -> dict[tuple[str, str], int] | None:
    """（员工 id，类型）→ 这一类里还没复核的天数；逐日异常没取到时为 None。"""
    if days is None:
        return None
    out: dict[tuple[str, str], int] = defaultdict(int)
    for d in days:
        if not d.get("reviewed"):
            for zh in flags(d.get("issueFlags")):
                out[(d.get("employeeId"), zh)] += 1
    return out


def _type_table(members: list[dict], field: str, zh: str, unreviewed: dict[tuple[str, str], int] | None) -> str:
    return _people_table([[who(p.get("employeeName"), p.get("weComAccount")), p.get("departmentName") or "无部门", p.get("attendanceGroupName") or "无考勤组",
                           p.get(field) or 0, "没取到" if unreviewed is None else unreviewed.get((p.get("employeeId"), zh), 0), p.get("issueDays") or 0]
                          for p in members],
                         ["姓名（账号）", "部门", "考勤组", f"{zh}天数", "其中未复核", "本月全部异常"])


def _review_text(item: dict) -> str:
    if item.get("reviewKind") is not None:
        return label("review_kind", item["reviewKind"])
    return "已复核" if item.get("reviewed") else "未复核"


_LAYOUT_ECHO = {"byType": "按类型看人", "makeup": "还能补卡的天", "employees": "一人一行", "days": "逐日"}


def _makeup_state(d: dict) -> str:
    """补卡状态按后端逐行给的 status，与概况计数同源；未设时限的天后端也标可补，单独算。"""
    if parse_makeup_deadline(d.get("makeupDeadlineUtc")) is None:
        return "未设时限"
    return "已过期" if label("issue_status", d.get("status")) == "已过期" else "可补"


def _makeup_text(d: dict, now: datetime) -> str:
    state = _makeup_state(d)
    if state == "未设时限":
        return "未设补卡时限，一直可补"
    deadline = parse_makeup_deadline(d.get("makeupDeadlineUtc"))
    at = deadline.astimezone(TENANT_TZ).strftime("%m-%d %H:%M")
    if state == "已过期":
        return f"补卡时限已过（{at}）"
    hours = int((deadline - now).total_seconds() // 3600)
    return f"可补，截止 {at}" + (f"（还有 {hours} 小时）" if hours > 0 else "（不到 1 小时）" if deadline > now else "")


def _day_row(d: dict) -> dict:
    """结构化的一天一行：只留文字用到的字段，类型、补卡与复核状态写成中文。"""
    row = {"date": str(d.get("date") or "")[:10], "name": d.get("employeeName"), "account": d.get("weComAccount"),
           "department": d.get("departmentName"), "types": flags(d.get("issueFlags"))}
    row.update({key: d[key] for key in ("lateMinutes", "earlyLeaveMinutes", "absentMinutes") if d.get(key)})
    deadline = parse_makeup_deadline(d.get("makeupDeadlineUtc"))
    row["makeup"] = _makeup_state(d)
    row["makeupDeadline"] = deadline.astimezone(TENANT_TZ).strftime("%Y-%m-%d %H:%M") if deadline else None
    row["review"] = _review_text(d)
    return row


def _days_line(item: dict, now: datetime) -> str:
    dept = item.get("departmentName") or "无部门"
    line = f"{str(item.get('date', ''))[5:10]} {who(item.get('employeeName'), item.get('weComAccount'))} / {dept} —— " + "、".join(flags(item.get("issueFlags")))
    if minute_parts := _minute_parts(item):
        line += "；" + " / ".join(minute_parts)
    return line + f"；{_makeup_text(item, now)}；{_review_text(item)}"


def _minute_parts(item: dict) -> list[str]:
    return [f"{zh} {minutes(item[key])}" for key, zh in (("lateMinutes", "迟到"), ("earlyLeaveMinutes", "早退"), ("absentMinutes", "旷工")) if item.get(key)]


def _own_day_row(d: dict, with_makeup: bool) -> dict:
    """只看一个人时的一天一行：人和部门已在回显里，只留日期、类型、分钟、复核；补卡状态各天不同时才逐行给。"""
    row = {key: value for key, value in _day_row(d).items() if key not in ("name", "account", "department")}
    if not with_makeup:
        row.pop("makeup")
        row.pop("makeupDeadline")
    return row


def _own_days_line(item: dict, now: datetime, with_makeup: bool) -> str:
    parts = ["、".join(flags(item.get("issueFlags")))]
    if minute_parts := _minute_parts(item):
        parts.append(" / ".join(minute_parts))
    if with_makeup:
        parts.append(_makeup_text(item, now))
    parts.append(_review_text(item))
    return f"{str(item.get('date', ''))[5:10]} —— " + "；".join(parts)


def _same_makeup_text(state: str, rows: list[dict]) -> str:
    if state == "已过期":
        return "这些天补卡时限都已过"
    if state == "未设时限":
        return "这些天都没设补卡时限，一直可补"
    earliest = earliest_makeup_deadline(rows)
    return "这些天都还可补" + (f"，最早 {earliest.astimezone(TENANT_TZ).strftime('%m-%d %H:%M')} 截止" if earliest else "")


@dataclass
class OverviewData:
    """概况与它背后的全量数据：people 是按人汇总、days 是逐日异常，都不带复核与补卡状态筛选；没取到时为 None，error 是原因。
    点名了类型时后端把按人汇总也筛成这几类的天，month 是同范围不按类型筛的按人汇总（按员工 id），给每人一句本月全部；没点名类型时为 None。"""
    overview: dict
    people: list[dict] | None
    people_error: str | None
    days: list[dict] | None
    days_error: str | None
    month: dict[str, dict] | None = None


async def _all_pages(fetch) -> list[dict]:
    """翻页取全：短页、空页或取够 totalCount 即止。"""
    items: list[dict] = []
    while True:
        body = await fetch(len(items))
        page = body.get("items") or []
        items.extend(page)
        if len(page) < OVERVIEW_PAGE or len(items) >= (body.get("totalCount") or 0):
            return items


def person_matches(person: dict, reviewed: bool | None) -> bool:
    """与后端按人筛选同义：未复核 = 还有没复核的天，已复核 = 全部天都复核了。"""
    if reviewed is None:
        return True
    return ((person.get("unreviewedDays") or 0) > 0) != reviewed


def day_matches(day: dict, reviewed: bool | None) -> bool:
    return reviewed is None or bool(day.get("reviewed")) == reviewed


def _shown_types(issue_types: list[str] | None) -> list[tuple[str, str]]:
    named = set(issue_types or [])
    return [(field, zh) for field, zh in ROW_TYPES if not named or TYPE_BY_LABEL[zh] in named]


def _review(people: list[dict]) -> dict:
    return {"unreviewedPeople": sum(1 for p in people if (p.get("unreviewedDays") or 0) > 0),
            "unreviewedDays": sum(p.get("unreviewedDays") or 0 for p in people),
            "correctedDays": sum(max((p.get("reviewedDays") or 0) - (p.get("confirmedDays") or 0), 0) for p in people),
            "confirmedDays": sum(p.get("confirmedDays") or 0 for p in people)}


def _is_open(d: dict) -> bool:
    return _makeup_state(d) == "可补"


def _makeup(days: list[dict]) -> dict:
    no_deadline, expired, open_ = 0, 0, []
    for d in days:
        state = _makeup_state(d)
        if state == "未设时限":
            no_deadline += 1
        elif state == "已过期":
            expired += 1
        else:
            open_.append(d)
    earliest = earliest_makeup_deadline(open_)
    return {"open": len(open_), "openEarliest": earliest.astimezone(TENANT_TZ).strftime("%Y-%m-%d %H:%M") if earliest else None,
            "expired": expired, "noDeadline": no_deadline}


def _top_dates(days: list[dict], shown: list[tuple[str, str]]) -> list[dict]:
    by_date: dict[str, list[dict]] = defaultdict(list)
    for d in days:
        by_date[str(d.get("date") or "")[:10]].append(d)
    out = []
    for when, rows in by_date.items():
        counts = {zh: sum(1 for r in rows if has(r.get("issueFlags"), TYPE_BY_LABEL[zh])) for _, zh in shown}
        top = max(counts.values(), default=0)
        # 并列时都写上，不按类型先后挑一个
        main = "、".join(zh for zh, n in counts.items() if n and n == top) or None
        out.append({"date": when, "people": len({r.get("employeeId") for r in rows}), "mainType": main})
    out.sort(key=lambda e: (-e["people"], e["date"]))
    return out[:TOP_DATES]


def _pending(days: list[dict], requests: list[tuple[str, dict]]) -> dict:
    issue_days: dict[str, set[str]] = defaultdict(set)
    for d in days:
        issue_days[d.get("employeeId")].add(str(d.get("date") or "")[:10])
    hits: set[tuple[str, str]] = set()
    for _, req in requests:
        eid = req.get("employeeId")
        lo = str(req.get("dateFrom") or req.get("date") or "")[:10]
        hi = str(req.get("dateTo") or req.get("date") or "")[:10]
        hits |= {(eid, d) for d in issue_days.get(eid, ()) if lo <= d <= hi}
    return {"people": len({eid for eid, _ in hits}), "days": len(hits)}


async def _completeness(api: HrcApi, token: str, from_: str, today: date) -> dict | None:
    period = await api.period_for_date(token, from_)
    if period is None:
        return None
    return data_completeness(await api.get_period(token, period["code"]), today)


async def collect_overview(api: HrcApi, token: str, *, from_: str, to: str, dept_id: str | None, group_id: str | None,
                           issue_types: list[str] | None, reviewed: bool | None, today: date) -> OverviewData:
    """按人汇总与逐日异常各翻页取全一次，概况的各项都从这两份全量里数，不受返回行数上限影响；复核与补卡状态在本地筛。"""
    scope = {"from_": from_, "to": to, "department_id": dept_id, "group_id": group_id, "issue_types": issue_types or None}
    month_scope = {**scope, "issue_types": None}

    async def whole_month() -> list[dict] | None:
        if not issue_types:
            return None
        return await _all_pages(lambda skip: api.list_issue_summaries(token, **month_scope, max_results=OVERVIEW_PAGE, skip=skip))

    (people, people_err), (days, days_err), (requests, _), (dc, dc_err), (month, _) = await asyncio.gather(
        attempt(_all_pages(lambda skip: api.list_issue_summaries(token, **scope, max_results=OVERVIEW_PAGE, skip=skip)), "按人汇总"),
        attempt(_all_pages(lambda skip: api.list_issues(token, **scope, max_results=OVERVIEW_PAGE, skip=skip)), "逐日异常"),
        attempt(all_requests(api, token, REQUEST_KINDS, from_, to, reverse("request_status", "审批中")), "审批中单据"),
        attempt(_completeness(api, token, from_, today), "数据齐备度"),
        attempt(whole_month(), "本月全部异常"))
    shown = _shown_types(issue_types)
    ov: dict = {"people": None, "days": None, "byType": None, "review": None, "makeup": None, "topDates": None,
                "pendingRequests": None, "dataCompleteness": None if dc_err else dc}
    if people is not None:
        hit = [p for p in people if person_matches(p, reviewed)]
        ov["people"] = len(hit)
        ov["days"] = sum((p.get("unreviewedDays") if reviewed is False else p.get("issueDays")) or 0 for p in hit)
        ov["byType"] = {zh: {"people": sum(1 for p in hit if (p.get(field) or 0) > 0), "days": sum(p.get(field) or 0 for p in hit)}
                        for field, zh in shown}
        ov["review"] = _review(people)
    if days is not None:
        hit_days = [d for d in days if day_matches(d, reviewed)]
        ov["makeup"] = _makeup(hit_days)
        ov["topDates"] = _top_dates(hit_days, shown)
        if requests is not None:
            ov["pendingRequests"] = _pending(hit_days, requests)
    month_by_id = {p.get("employeeId"): p for p in month} if month is not None else None
    return OverviewData(ov, people, people_err, days, days_err, month_by_id)


async def issue_overview(api: HrcApi, token: str, *, from_: str, to: str, dept_id: str | None, group_id: str | None,
                         issue_types: list[str] | None, reviewed: bool | None, today: date) -> dict:
    """同样筛选范围的全量概况（D858）；每项没取到为 None。要同时拿全量行时用 collect_overview。"""
    return (await collect_overview(api, token, from_=from_, to=to, dept_id=dept_id, group_id=group_id,
                                   issue_types=issue_types, reviewed=reviewed, today=today)).overview


def _by_type_label(reviewed: bool | None) -> str:
    # 按是否复核筛的是人，这些人的类型天数是全部异常天，不只是未复核或已复核的那些
    return "按类型" if reviewed is None else "按类型（这些人的全部异常天）"


def _types_scope(types_zh: list[str]) -> str:
    """点名了类型时，后端给的人数天数都只算这几类的天，说在每个数字前面。"""
    if not types_zh:
        return ""
    return f"这一类（{types_zh[0]}）里 " if len(types_zh) == 1 else f"这几类（{'、'.join(types_zh)}）里 "


def overview_lines(ov: dict, reviewed: bool | None, types_zh: list[str] | None = None) -> list[str]:
    """概况写给 HR 的几句；没取到的项照实说没取到，不拿列出的行代算。"""
    lines = []
    within = _types_scope(types_zh or [])
    if ov["people"] is None:
        lines.append("人数与按类型的计数没取到")
    else:
        if reviewed is False:
            head = f"{within}{ov['people']} 人还有未复核的天，共 {ov['days']} 天未复核"
        elif reviewed is True:
            head = f"{within}{ov['people']} 人有已复核的异常天"
        else:
            head = f"{within}{ov['people']} 人有异常，共 {ov['days']} 天"
        types = "、".join(f"{zh} {v['people']} 人 {v['days']} 天" for zh, v in ov["byType"].items() if v["people"])
        lines.append(head + (f"；{_by_type_label(reviewed)}：{types}（{OVERLAP_NOTE}）" if types else ""))
        r = ov["review"]
        lines.append(f"复核：{within or '全范围 '}{r['unreviewedPeople']} 人还有未复核的天（共 {r['unreviewedDays']} 天），已纠正 {r['correctedDays']} 天，确认无误 {r['confirmedDays']} 天")
    mk = ov["makeup"]
    if mk is None:
        lines.append("补卡状态没取到")
    else:
        part = f"补卡：可补 {mk['open']} 天" + (f"（最早 {mk['openEarliest'][5:]} 截止）" if mk["openEarliest"] else "") + f"，已过期 {mk['expired']} 天"
        lines.append(part + (f"，未设补卡时限 {mk['noDeadline']} 天" if mk["noDeadline"] else ""))
    if ov["topDates"] is None:
        lines.append("异常集中在哪几天没取到")
    elif ov["topDates"]:
        lines.append("异常最集中的日子：" + "、".join(
            f"{t['date'][5:]} {t['people']} 人" + (f"（主要是{t['mainType']}）" if t["mainType"] else "") for t in ov["topDates"]))
    pending = ov["pendingRequests"]
    if pending is None:
        lines.append("审批中单据没取到")
    elif pending["people"]:
        lines.append(f"其中 {pending['people']} 人 {pending['days']} 天当天有审批中的单据，可以先等审批结果")
    # 过时原因另有一句提示，这里只说导入齐备度
    dc = ov["dataCompleteness"]
    completeness = completeness_text({**dc, "stale": False} if dc else None)
    if completeness:
        lines.append(completeness)
    return lines


def _sort_people(people: list[dict], issue_types: list[str]) -> list[dict]:
    # 只点名一种类型时按这一类的天数排，再按未复核天数；其余情形未复核多的在前，HR 优先处理还没看过的
    if len(issue_types) == 1:
        field = FIELD_BY_TYPE[issue_types[0]]
        return sorted(people, key=lambda p: (-(p.get(field) or 0), -(p.get("unreviewedDays") or 0)))
    return sorted(people, key=lambda p: -(p.get("unreviewedDays") or 0))


def _type_groups(people: list[dict]) -> list[tuple[str, str, list[dict]]]:
    """按类型分组：类型按固定顺序，组内按这一类的天数从多到少、再按未复核天数；没有人的类型不列。"""
    groups = []
    for field, zh in ROW_TYPES:
        members = sorted((p for p in people if (p.get(field) or 0) > 0),
                         key=lambda p: (-(p.get(field) or 0), -(p.get("unreviewedDays") or 0)))
        if members:
            groups.append((field, zh, members))
    return groups


def _default_layout(ov: dict, from_: str, to: str, today: date) -> str:
    """周期没结束且还有能补卡的天，先列这些天；其余按类型分组。"""
    in_progress = _period_started({"dateFrom": from_}, today) and not _period_ended({"dateTo": to}, today)
    return "makeup" if in_progress and (ov["makeup"] or {}).get("open") else "byType"


def _size(text: str, structured: dict) -> int:
    return len(text) + len(json.dumps(structured, ensure_ascii=False))


def _within_budget(render, most: int) -> tuple[str, dict]:
    """render(n) 列 n 行（按类型时是每类 n 人）；放不下 most 行时二分找单次预算内能放的最多行数。"""
    best = render(most)
    if _size(*best) <= RESULT_BUDGET:
        return best
    lo, hi, best = 0, most - 1, render(0)
    while lo <= hi:
        mid = (lo + hi) // 2
        out = render(mid)
        if _size(*out) <= RESULT_BUDGET:
            best, lo = out, mid + 1
        else:
            hi = mid - 1
    return best


async def _unfiltered_by_type(api: HrcApi, token: str, from_: str, to: str, dept_id, group_id, reviewed) -> str:
    """点名的类型一个都没有时，同一范围不按类型筛的人数与天数。"""
    scope = {"from_": from_, "to": to, "department_id": dept_id, "group_id": group_id, "reviewed": reviewed}
    (people, p_err), (days, d_err) = await asyncio.gather(
        attempt(api.list_issue_summaries(token, **scope, max_results=1), "人数"), attempt(api.list_issues(token, **scope, max_results=1), "天数"))
    if p_err or d_err:
        return "不按类型筛的总数没取到"
    if not days.get("totalCount"):
        return "不按类型筛也没有考勤异常"
    return f"不按类型筛共 {people.get('totalCount', 0)} 人 {days['totalCount']} 天有异常"


async def _empty_text(api: HrcApi, token: str, ov: dict | None, *, from_: str, to: str, dept_id, group_id,
                      types_arg: list[str], reviewed: bool | None, status_arg: str | None) -> str:
    """结果为空时按筛选条件说清，并给同一范围不带该筛选的数（D861）；没有筛选才说没有考勤异常。"""
    review = (ov or {}).get("review")
    makeup = (ov or {}).get("makeup")
    if status_arg:
        text = f"这个范围里没有补卡{status_arg}的异常天"
        if makeup is None:
            return text + "；同范围其他补卡状态的天数没取到"
        if status_arg == "可补":
            return text + f"（可补 0 天）；另有 {makeup['expired']} 天已过期"
        return text + f"（已过期 0 天）；另有 {makeup['open'] + makeup['noDeadline']} 天还可补"
    if types_arg:
        return f"这个范围里没有{'、'.join(types_arg)}的异常天；" + await _unfiltered_by_type(api, token, from_, to, dept_id, group_id, reviewed)
    if reviewed is True:
        if review is None:
            return "这个范围里还没有已复核的异常天；全范围未复核人数没取到"
        if review["unreviewedPeople"] == 0:
            return "这个范围里没有考勤异常"
        return f"这个范围里还没有已复核的异常天；全范围 {review['unreviewedPeople']} 人还有未复核的天"
    if reviewed is False:
        reviewed_days = review["correctedDays"] + review["confirmedDays"] if review else 0
        return "这个范围里没有未复核的异常天" + (f"；已复核 {reviewed_days} 天" if reviewed_days else "")
    return "这个范围里没有考勤异常"


async def run(api: HrcApi, token: str, arguments: dict, now: datetime | None = None) -> ToolOutcome:
    now = now or datetime.now(timezone.utc)
    today = now.astimezone(TENANT_TZ).date()
    code = str(arguments.get("period", "")).strip()
    view = (arguments.get("view") or "employees").strip()
    if not PERIOD_RE.match(code):
        return ToolOutcome(f"周期编码格式不对：「{code}」，要 YYYY-MM。", {"period": code, "outcome": "bad_period"}, is_error=True)
    try:
        date_range = await _period_range(api, token, code)
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}（周期 {code}）", {"period": code, "outcome": "error"}, is_error=True)
    if date_range is None:
        return ToolOutcome(f"{code} 还没有这个周期，查不到它的异常；可以用 hrc_get_period_status 看现有的周期。", {"period": code, "outcome": "not_found"}, is_error=True)
    from_, to = date_range

    if view not in ("employees", "days"):
        return ToolOutcome(f"没有 view={view} 这种视图，只有 employees 或 days。", {"period": code, "outcome": "bad_view"}, is_error=True)

    status_arg = arguments.get("status")
    employee_arg = arguments.get("employee")
    if view == "employees" and (status_arg or employee_arg):
        return ToolOutcome("status / employee 只在按天视图（view=days）有效，加上 view=days 再传。",
                           {"period": code, "outcome": "bad_input"}, is_error=True)

    types_arg = arguments.get("types") or []
    issue_types = []
    for want in types_arg:
        en = TYPE_BY_LABEL.get(want)
        if en is None:
            return ToolOutcome(f"没有叫「{want}」的异常类型；可选：{'、'.join(TYPE_BY_LABEL)}", {"period": code, "outcome": "bad_type"}, is_error=True)
        issue_types.append(en)

    status_en = None
    if status_arg:
        status_en = STATUS_BY_LABEL.get(status_arg)
        if status_en is None:
            return ToolOutcome(f"没有叫「{status_arg}」的补卡状态；可选：{'、'.join(STATUS_BY_LABEL)}", {"period": code, "outcome": "bad_status"}, is_error=True)

    reviewed = arguments.get("reviewed")
    limit = arguments.get("limit")
    limit = 50 if limit is None else int(limit)
    limit = max(1, min(limit, MAX_LIMIT))

    filters_echo = []
    scoped: list[str] = []
    filters_structured: dict = {"department": None, "group": None, "employee": None, "types": types_arg or None,
                                "reviewed": reviewed, "status": status_arg}
    dept_id = group_id = None
    emp = None
    try:
        dept_name = (arguments.get("department") or "").strip()
        if dept_name:
            dept = await resolve_department(api, token, dept_name)
            dept_id = dept["id"]
            scoped.append("部门")
            filters_structured["department"] = dept.get("path") or dept.get("name")
            filters_echo.append(f"部门 {filters_structured['department']}")
        group_name = (arguments.get("group") or "").strip()
        if group_name:
            grp = await resolve_group(api, token, group_name)
            group_id = grp["id"]
            scoped.append("考勤组")
            filters_structured["group"] = grp.get("name")
            filters_echo.append(f"考勤组 {grp.get('name')}")
        if view == "days" and employee_arg:
            emp = await resolve_employee(api, token, str(employee_arg).strip())
            filters_structured["employee"] = who(emp.get("name"), _account(emp))
            filters_echo.append(f"只看 {filters_structured['employee']} / {'；'.join(_departments(emp)) or '无部门'}")
    except ResolveError as err:
        return ToolOutcome(str(err), {"period": code, "outcome": "unresolved"}, is_error=True)

    if types_arg:
        filters_echo.append("类型 " + "、".join(types_arg))
    if reviewed is not None:
        filters_echo.append("已复核" if reviewed else "未复核")
    if status_arg:
        filters_echo.append(f"补卡 {status_arg}")

    overview = None
    month = all_days = None
    explicit = bool(arguments.get("view") or types_arg or status_arg or emp)
    if emp:
        # 只看一个人时不给全范围概况：那是别人的数字；一个人一个月的异常天数放得下，行本身就是全量
        try:
            body = await api.list_issues(token, from_=from_, to=to, employee_id=emp["id"], department_id=dept_id, group_id=group_id,
                                         issue_types=issue_types or None, reviewed=reviewed, status=status_en, max_results=limit)
        except BackendError as err:
            return ToolOutcome(f"查询没有完成：{err.message}（周期 {code}）", {"period": code, "outcome": "error"}, is_error=True)
        rows = body.get("items") or []
        total_count = body.get("totalCount", len(rows))
        layout = "days"
        dc, _ = await attempt(_completeness(api, token, from_, today), "数据齐备度")
    else:
        data = await collect_overview(api, token, from_=from_, to=to, dept_id=dept_id, group_id=group_id,
                                      issue_types=issue_types, reviewed=reviewed, today=today)
        overview, month, all_days = data.overview, data.month, data.days
        layout = view if explicit else _default_layout(overview, from_, to, today)
        per_person = layout in ("employees", "byType")
        source, source_err = (data.people, data.people_error) if per_person else (data.days, data.days_error)
        if source is None:
            return ToolOutcome(f"查询没有完成：{source_err}（周期 {code}）", {"period": code, "outcome": "error"}, is_error=True)
        if per_person:
            rows = [p for p in source if person_matches(p, reviewed)]
            if layout == "employees":
                rows = _sort_people(rows, issue_types)
        elif layout == "makeup":
            rows = sorted((d for d in source if day_matches(d, reviewed) and _is_open(d)),
                          key=lambda d: (parse_makeup_deadline(d.get("makeupDeadlineUtc")), str(d.get("date") or "")))
        else:
            rows = [d for d in source if day_matches(d, reviewed) and (status_arg is None or label("issue_status", d.get("status")) == status_arg)]
        total_count = len(rows)
        dc = overview["dataCompleteness"]
    note = (stale_note_text(code, dc["staleReasons"]) if dc["stale"] else None) if dc else await stale_note(api, token, code)

    echo = f"{code} / {_LAYOUT_ECHO[layout]}" + ("，" + "；".join(filters_echo) if filters_echo else "")
    structured = {"outcome": "ok", "staleNote": note, "period": code, "view": view, "layout": layout, "filters": filters_structured,
                  "overview": overview, "totalCount": total_count, "returned": 0, "items": [], "byTypeGroups": None, "truncated": None}

    if total_count == 0:
        empty = await _empty_text(api, token, overview, from_=from_, to=to, dept_id=dept_id, group_id=group_id,
                                  types_arg=types_arg, reviewed=reviewed, status_arg=status_arg)
        return ToolOutcome(four_parts(echo, empty + "。" + ("\n" + note if note else ""), "查询范围内零条记录。", NEXT_STEP), structured)

    same_makeup = None
    if overview is not None:
        head_lines = overview_lines(overview, reviewed, types_arg)
    else:
        fetched_all = len(rows) >= total_count
        by_type = "、".join(f"{zh} {n} 天" for _, zh in ROW_TYPES if (n := sum(1 for it in rows if has(it.get("issueFlags"), TYPE_BY_LABEL[zh]))))
        head_lines = [f"{total_count} 个异常日" + (f"；按类型：{by_type}（{OVERLAP_NOTE}）" if by_type and fetched_all else "")]
        states = {_makeup_state(d) for d in rows}
        same_makeup = states.pop() if len(states) == 1 else None
        if same_makeup:
            head_lines.append(_same_makeup_text(same_makeup, rows))
        # 过时原因另有一句提示，这里只说导入齐备度
        completeness = completeness_text({**dc, "stale": False} if dc else None)
        if completeness:
            head_lines.append(completeness)
        structured["sameMakeup"] = same_makeup
    next_step = (NEXT_STEP + " " + CONFIRM_HINT) if emp else NEXT_STEP_WITH_ISSUES

    def result(listed: str, basis: list[str], extra: dict, truncated: dict | None) -> tuple[str, dict]:
        conclusion = "\n".join([*head_lines, listed + "。"]) + ("\n" + note if note else "")
        nxt = next_step + (_export_hint(arguments) if truncated else "")
        return four_parts(echo, conclusion, "\n".join(basis), nxt), {**structured, **extra, "truncated": truncated}

    if layout == "byType":
        groups = _type_groups(rows)
        unreviewed = _unreviewed_by_type(all_days)

        def render(cap: int) -> tuple[str, dict]:
            out_groups, basis = [], []
            for field, zh, members in groups:
                shown = [_type_row(p, field) for p in members[:cap]]
                more = len(members) - len(shown)
                out_groups.append({"type": zh, "people": len(members), "days": sum(p.get(field) or 0 for p in members), "rows": shown, "more": more})
                basis.append(f"{zh} {len(members)} 人 {out_groups[-1]['days']} 天" + (f"，另有 {more} 人没列出" if more else "") + "：")
                if shown:
                    basis.append(_type_table(members[:cap], field, zh, unreviewed))
            not_listed = sum(g["more"] for g in out_groups)
            budget_cut = cap < TYPE_GROUP_ROWS and any(len(m) > cap for _, _, m in groups)
            listed = (f"下面{_by_type_label(reviewed)}看人：类型按固定顺序列，不代表轻重；每类按这一类的天数从多到少，列前 {cap} 人"
                      + ("（单次结果放不下更多）" if budget_cut else ""))
            truncated = {"rows": not_listed, "budget": budget_cut} if not_listed else None
            return result(listed, basis, {"byTypeGroups": out_groups, "returned": sum(len(g["rows"]) for g in out_groups)}, truncated)

        text, final = _within_budget(render, TYPE_GROUP_ROWS)
        return ToolOutcome(text, final)

    def render(n: int) -> tuple[str, dict]:
        shown = rows[:n]
        has_total = False
        if layout == "employees":
            order = f"按{types_arg[0]}天数从多到少、再按未复核天数" if len(issue_types) == 1 else "未复核天数多的在前"
            listed = f"下面一人一行，{order}"
            if types_arg:
                items = [_typed_person_row(p, types_arg, month) for p in shown]
            else:
                items = [_person_row(p) for p in shown]
            basis = [_employees_table(items, types_arg)]
        elif emp:
            listed = "下面逐日一行"
            items = [_own_day_row(d, same_makeup is None) for d in shown]
            basis = [_own_days_line(d, now, same_makeup is None) for d in shown]
        else:
            if layout == "makeup":
                listed = f"周期还没结束，下面先列员工还能自己补卡的天，按补卡截止从早到晚，共 {total_count} 天"
            else:
                listed = f"下面逐日一行，符合筛选的共 {total_count} 天"
            has_total = True
            items = [_day_row(d) for d in shown]
            basis = [_days_line(d, now) for d in shown]
        budget_cut = n < min(limit, total_count)
        truncated = {"rows": total_count - n, "budget": budget_cut} if n < total_count else None
        if truncated:
            listed += f"；只列出前 {n} 行" + ("" if has_total else f"，共 {total_count}") + ("（单次结果放不下更多）" if budget_cut else "")
        return result(listed, basis, {"items": items, "returned": n}, truncated)

    text, final = _within_budget(render, min(limit, len(rows)))
    return ToolOutcome(text, final)


SPEC = ToolSpec(
    name="hrc_list_period_issues",
    description=DESCRIPTION,
    input_schema=INPUT_SCHEMA,
    output_schema=OUTPUT_SCHEMA,
    permission="Attendance.Calculation",
    handler=run,
)
