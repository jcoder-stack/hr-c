import asyncio
from collections import Counter
from dataclasses import dataclass, field
from datetime import date, datetime

import httpx

from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..changes import resolve
from ..changes.resolve import ResolveError
from ..days import TENANT_TZ, earliest_makeup_deadline
from ..labels import label, reverse
from ..periods import PUNCH_NOT_IMPORTED, PUNCH_PARTIAL_PREFIX, Period, _period_ended, parse_periods, stale_action, stale_reasons
from ..text import CONFIRM_HINT, four_parts
from . import ToolOutcome, ToolSpec
from .period_issues import MAX_LIMIT

# 每类最多列几条：展示上限，不是业务规则
_TOP = 10
# 同时在途的后端请求上限：周期多时不能一次性全压给后端，技术参数不是业务规则
_CONCURRENCY = 4
# 企微那边要改规则名，HR.C 里没有可做的事；暂存行未处理的账号已由未绑定账号一类覆盖
_WECOM_SIDE = "企微规则与分配不一致"
_COVERED_BY_UNBOUND = "有暂存行未处理的账号"

DESCRIPTION = (
    "一次列出现在要 HR 处理的事，按类写各自的单位、不给合计：已结束未封账周期的异常待复核（几人几天，其中补卡还没过期的几天和最早截止日）、"
    "周期状态提醒（数字过时要重算、打卡没导或不齐、周期已结束还没封账）、配置问题（含进行中的周期，缺组缺排班要月底前补好）、待处理的未绑定企微账号。"
    "进行中的周期只附一行目前的异常天数，不算待办，周期结束后再处理。"
    "HR 问「这周有什么要处理的」「帮我巡检一下」时先用它，要细节再用各类对应的工具。"
    "可选 department（部门名或路径，含下级）只缩小可补异常和配置问题两类的范围；未绑定账号没有部门，周期提醒与部门无关，这两类照常给全量。"
    "不要用它看某个人：某个人的异常归类与还能不能补卡用 hrc_classify_employee_issues；要分析某个人异常的原因用 hrc_get_employee_evidence。"
    "也不要用它查某天为什么这么判（用 hrc_explain_day）或做某个月能不能封账的详细检查（用 hrc_get_period_status）。"
)
INPUT_SCHEMA = {"type": "object", "properties": {"department": {"type": "string", "description": "部门名或完整路径，含下级；不传则全公司"}}}
_GROUP_SCHEMA = {"type": "object", "properties": {"count": {"type": "integer"}, "items": {"type": "array", "items": {"type": "object"}},
                                                  "failed": {"type": "array", "items": {"type": "object"}}}}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "department": {"type": ["string", "null"], "description": "筛选的部门路径；没筛为空"},
    "periods": {"type": "array", "items": {"type": "string"}}, "incomplete": {"type": "boolean"},
    "issues": {"type": "object", "description": "已结束未封账周期的异常待复核；count 是异常天数，items 每个周期一行（人数、天数、可补天数、最早截止）",
               "properties": {"count": {"type": "integer"}, "items": {"type": "array", "items": {"type": "object"}}, "failed": {"type": "array", "items": {"type": "object"}}}},
    "reminders": _GROUP_SCHEMA,
    "setup": {"type": "object", "description": "配置问题；count 是涉及的人数，items 按（人, 类型）一行",
              "properties": {"count": {"type": "integer"}, "items": {"type": "array", "items": {"type": "object"}}, "failed": {"type": "array", "items": {"type": "object"}}}},
    "unbound": _GROUP_SCHEMA,
    "inProgress": {"type": "array", "description": "进行中的周期目前的异常天数，不计入待办", "items": {"type": "object", "properties": {
        "period": {"type": "string"}, "issueDays": {"type": "integer"}}}},
    "wecomSide": {"type": "object", "description": "企微规则与分配不一致的人数，不算待办", "properties": {
        "count": {"type": "integer"}, "accounts": {"type": "array", "items": {"type": "string"}}}}}}


@dataclass
class _Group:
    count: int = 0
    items: list[dict] = field(default_factory=list)
    failed: list[dict] = field(default_factory=list)
    notes: list[str] = field(default_factory=list)
    fetched: int = 0
    people_by_type: list = field(default_factory=list)

    def fail(self, scope: str, err: Exception) -> None:
        reason = err.message if isinstance(err, BackendError) else "暂时连不上后端"
        self.failed.append({"scope": scope, "reason": reason})

    def as_dict(self) -> dict:
        return {"count": self.count, "items": self.items[:_TOP], "failed": self.failed}


async def _attempt(coro):
    """单个调用失败只影响它那一格；返回 (结果, 异常)。令牌过期不算单格失败，交给 server 的统一处理。"""
    try:
        return await coro, None
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError) as err:
        return None, err


def _earliest_deadline(rows: list[dict]) -> str | None:
    """补卡截止日（租户时区的 M/D）。没设补卡时限的行没有截止，全都没有就返回 None。"""
    first = earliest_makeup_deadline(rows)
    if first is None:
        return None
    first = first.astimezone(TENANT_TZ)
    return f"{first.month}/{first.day}"


def _issue_part(item: dict) -> str:
    part = f"异常待复核 {item['people']} 人 {item['days']} 天"
    if item["makeupDays"] and item["earliestDeadline"]:
        part += f"（其中 {item['makeupDays']} 天补卡 {item['earliestDeadline']} 截止）"
    return part


def _period_lines(open_periods: list[Period], issues: _Group, reminders: _Group) -> list[str]:
    """每个周期一行，周期在前、各项用「；」连；异常里已经写了人数，封账那一项就不再重复未复核人数。"""
    issue_by = {i["period"]: i for i in issues.items}
    lines = []
    for p in sorted(open_periods, key=lambda p: p.date_from):
        parts = [_issue_part(issue_by[p.code])] if p.code in issue_by else []
        by_kind = {r["kind"]: r for r in reminders.items if r["period"] == p.code}
        for kind in ("punch", "stale", "ended"):
            r = by_kind.get(kind)
            if not r:
                continue
            part = r["part"]
            if kind == "ended" and p.code not in issue_by and r["unreviewed"] is not None:
                part += f"（未复核 {r['unreviewed']} 人）"
            parts.append(part)
        if parts:
            lines.append(f"{p.code}：" + "；".join(parts))
    return lines


def _collect_issues(group: _Group, p: Period, results: list) -> None:
    """results：已结束周期的三次取数——可补那一页、未复核天数、未复核人数，各是 (结果, 异常)。"""
    for _, err in results:
        if err:
            group.fail(p.code, err)
            return
    (open_body, _), (days_body, _), (people_body, _) = results
    group.fetched += 1
    days, people = days_body.get("totalCount") or 0, people_body.get("totalCount") or 0
    if not days and not people:
        return
    rows = open_body.get("items") or []
    makeup_days = open_body.get("totalCount", len(rows))
    # 后端只能按日期排；取回的只是日期最早的一页，截止更早的可能在没取回的部分里
    if makeup_days > len(rows):
        group.notes.append(f"{p.code} 最早截止日取自按日期最早的 {len(rows)} 条。")
    group.count += days
    group.items.append({"period": p.code, "people": people, "days": days, "makeupDays": makeup_days, "earliestDeadline": _earliest_deadline(rows)})


def _collect_reminders(group: _Group, p: Period, wb: dict | None, err: Exception | None, today: date, readiness: dict | None) -> None:
    # 还没开始的周期没有可做的事，不提醒
    if p.date_from > today:
        return
    if err:
        group.fail(p.code, err)
        return
    group.fetched += 1
    ended = _period_ended(wb, today)
    reasons = stale_reasons(wb, today)
    # 进行中的周期打卡本来就没导全，只有周期结束后打卡还缺才是要处理的事
    punch = [r for r in reasons if r == PUNCH_NOT_IMPORTED or r.startswith(PUNCH_PARTIAL_PREFIX)] if ended else []
    other = [r for r in reasons if r != PUNCH_NOT_IMPORTED and not r.startswith(PUNCH_PARTIAL_PREFIX)]
    found = []
    if other:
        found.append(("stale", f"{p.code} 数字可能已过时：" + "；".join(other) + "。" + stale_action(other), "数字可能已过时：" + "、".join(other), None))
    if punch:
        found.append(("punch", f"{p.code} {punch[0]}。" + stale_action(punch), punch[0], None))
    if ended:
        # 封账检查只是补充：没取到就不带人数，提醒照给
        unreviewed = (readiness.get("unreviewedEmployees") or 0) if readiness else None
        text = f"{p.code} 已于 {str(wb.get('dateTo'))[:10]} 结束，还没封账" + (f"，未复核 {unreviewed} 人" if unreviewed is not None else "") + "。"
        found.append(("ended", text, "还没封账", unreviewed))
    group.count += len(found)
    group.items += [{"period": p.code, "kind": kind, "text": text, "part": part, "unreviewed": unrev} for kind, text, part, unrev in found]


@dataclass
class _Setup:
    """配置问题跨周期按（人, 类型）去重：同一个人同一类问题在几个周期都出现，只算一件事。"""
    pairs: dict[tuple, dict] = field(default_factory=dict)
    wecom_side: dict[object, str] = field(default_factory=dict)
    probe_failed: list[str] = field(default_factory=list)


def _who(row: dict) -> tuple[object, str]:
    shown = row.get("weComAccount") or f"{row.get('employeeName') or '某人'}（无企微账号）"
    # 没有任何身份的行不合并，免得少算
    return row.get("employeeId") or row.get("weComAccount") or row.get("employeeName") or id(row), shown


def _collect_setup(group: _Group, acc: _Setup, p: Period, body: dict | None, err: Exception | None, today: date) -> None:
    # 还没开始的周期不查配置问题，与周期提醒一致
    if p.date_from > today:
        return
    if err:
        group.fail(p.code, err)
        return
    group.fetched += 1
    if body.get("probeFailed"):
        acc.probe_failed.append(p.code)
    for r in body.get("items") or []:
        kind = label("setup_issue", r.get("type"))
        key, shown = _who(r)
        if kind == _WECOM_SIDE:
            acc.wecom_side.setdefault(key, shown)
        elif kind != _COVERED_BY_UNBOUND:
            entry = acc.pairs.setdefault((key, kind), {"account": shown, "type": kind, "periods": []})
            if p.code not in entry["periods"]:
                entry["periods"].append(p.code)


def _finish_setup(group: _Group, acc: _Setup) -> None:
    entries = sorted(acc.pairs.values(), key=lambda e: (e["type"], e["account"]))
    keys = {key for key, _ in acc.pairs}
    group.count = len(keys)
    group.items = [{**e, "text": f"{e['account']} {e['type']}（{'、'.join(e['periods'])}）"} for e in entries]
    group.people_by_type = Counter(e["type"] for e in entries).most_common()
    if acc.probe_failed:
        group.notes.append(f"{'、'.join(acc.probe_failed)} 排班探测失败，排班类计数不完整。")


def _section(title: str, group: _Group, lines: list[str]) -> str | None:
    """没有明细、说明和失败可写的类不占篇幅；结论里已经写了数量。"""
    shown = lines[:_TOP]
    body = [f"  - {line}" for line in shown] + [f"  {n}" for n in group.notes] + [f"  {f['scope']} 没取到：{f['reason']}" for f in group.failed]
    if not body:
        return None
    head = title + (f"（列出前 {len(shown)} 条）" if len(lines) > len(shown) else "")
    return "\n".join([head + "：", *body])


async def _fetch_period(api: HrcApi, token: str, p: Period, today: date, dept_id: str | None, limited):
    """一个周期的取数：未开始的周期什么都不查；已结束的取异常待复核，进行中的只取目前的异常天数。"""
    if p.date_from > today:
        return None, None, None, None
    wb_res = await limited(api.get_period(token, p.code))
    wb = wb_res[0]
    ended = _period_ended(wb, today) if wb else p.date_to < today
    span = {"from_": p.date_from.isoformat(), "to": p.date_to.isoformat(), "department_id": dept_id}
    setup_task = limited(api.list_setup_issues(token, p.code, department_id=dept_id))
    if ended:
        issue_task = asyncio.gather(
            limited(api.list_issues(token, **span, reviewed=False, status="Open", max_results=MAX_LIMIT)),
            limited(api.list_issues(token, **span, reviewed=False, max_results=1)),
            limited(api.list_issue_summaries(token, **span, reviewed=False, max_results=1)))
    else:
        issue_task = limited(api.list_issues(token, **span, max_results=1))
    setup_res, issue_res = await asyncio.gather(setup_task, issue_task)
    return wb_res, setup_res, issue_res, ended


async def run(api: HrcApi, token: str, arguments: dict, today: date | None = None, now: datetime | None = None) -> ToolOutcome:
    today = today or datetime.now(TENANT_TZ).date()
    issues, reminders, setup, unbound = _Group(), _Group(), _Group(), _Group()
    setup_acc = _Setup()
    in_progress: list[dict] = []
    gate = asyncio.Semaphore(_CONCURRENCY)

    async def limited(coro):
        async with gate:
            return await _attempt(coro)

    dept_name = str(arguments.get("department") or "").strip()
    dept_id, dept_path = None, None
    if dept_name:
        try:
            d = await resolve.department(api, token, dept_name)
        except Unauthorized:
            raise
        except ResolveError as err:
            return ToolOutcome(str(err), {"department": None}, is_error=True)
        except Forbidden:
            return ToolOutcome("没有查看部门的权限，请找管理员开通。", {"department": None}, is_error=True)
        except (BackendError, httpx.HTTPError) as err:
            reason = err.message if isinstance(err, BackendError) else "暂时连不上后端"
            return ToolOutcome(f"部门没能对上：{reason}，稍后再试。", {"department": None}, is_error=True)
        dept_id, dept_path = d["id"], d["path"]

    period_list, period_err = await limited(api.list_periods(token))
    open_periods = [p for p in parse_periods(period_list or []) if not p.closed]
    if period_err:
        for g in (issues, reminders, setup):
            g.fail("周期列表", period_err)

    results = await asyncio.gather(limited(api.list_unbound_accounts(token, status=reverse("unbound_status", "待处理"), max_results=_TOP)),
                                   *(_fetch_period(api, token, p, today, dept_id, limited) for p in open_periods))
    (unbound_body, unbound_err), period_results = results[0], results[1:]
    ended = [p.code for p, r in zip(open_periods, period_results) if r[3]]
    readiness = dict(zip(ended, await asyncio.gather(*(limited(api.get_close_readiness(token, code)) for code in ended))))
    for p, (wb_res, setup_res, issue_res, is_ended) in zip(open_periods, period_results):
        if wb_res is None:
            continue
        wb, wb_err = wb_res
        _collect_reminders(reminders, p, wb, wb_err, today, readiness.get(p.code, (None, None))[0])
        _collect_setup(setup, setup_acc, p, setup_res[0], setup_res[1], today)
        if is_ended:
            _collect_issues(issues, p, issue_res)
        elif not issue_res[1]:
            in_progress.append({"period": p.code, "issueDays": issue_res[0].get("totalCount") or 0})
    _finish_setup(setup, setup_acc)
    if unbound_err:
        unbound.fail("未绑定账号", unbound_err)
    else:
        unbound.fetched = 1
        accounts = [a.get("account") for a in unbound_body.get("items") or []]
        unbound.count = unbound_body.get("totalCount") or len(accounts)
        unbound.items = [{"account": a} for a in accounts]

    groups = {"issues": issues, "reminders": reminders, "setup": setup, "unbound": unbound}
    failed_groups = [g for g in groups.values() if g.failed]
    incomplete = bool(failed_groups)
    has_todo = any(g.count for g in groups.values())
    wecom_side = list(setup_acc.wecom_side.values())
    structured = {"department": dept_path, "periods": [p.code for p in open_periods], "incomplete": incomplete, **{k: g.as_dict() for k, g in groups.items()},
                  "inProgress": in_progress, "wecomSide": {"count": len(wecom_side), "accounts": wecom_side[:_TOP]}}
    structured["issues"]["items"] = issues.items

    # 一格都没取到时说「没有要处理的事」等于谎报一切正常
    if incomplete and not any(g.fetched for g in groups.values()):
        reasons = list(dict.fromkeys(f["reason"] for g in failed_groups for f in g.failed))
        return ToolOutcome(f"待办没取到：{'；'.join(reasons)}。稍后再问一次，或直接用对应工具查。", structured, is_error=True)

    codes = "、".join(p.code for p in open_periods)
    scope = f"部门「{dept_path}」（含下级）" if dept_path else "全部"
    echo = f"{scope}未封账周期（{codes}）的待办" if open_periods else "待办（现在没有未封账的周期，只查了未绑定账号）"

    lines = _period_lines(open_periods, issues, reminders)
    if setup.count:
        lines.append(f"配置问题：{setup.count} 人（" + "、".join(f"{t} {n} 人" for t, n in setup.people_by_type) + "）")
    if unbound.count:
        lines.append(f"企微账号未绑定：{unbound.count} 个")
    if has_todo:
        conclusion = "\n".join(f"  - {line}" for line in lines)
        conclusion = "要处理的事：\n" + conclusion + ("\n  另有 %d 类没取到，以上不含没取到的部分" % len(failed_groups) if incomplete else "")
    elif incomplete:
        conclusion = f"取到的部分里没有待办，另有 {len(failed_groups)} 类没取到"
    else:
        conclusion = "没有要处理的事"
    if in_progress:
        conclusion += "\n" + "\n".join(f"  {i['period']} 进行中，" + (f"目前 {i['issueDays']} 天异常，周期结束后再处理" if i["issueDays"] else "目前没有异常") for i in in_progress)

    unbound_names = "、".join(i["account"] for i in unbound.items) + ("…" if unbound.count > len(unbound.items) else "")
    sections = [
        _section("异常待复核", issues, []),
        _section("周期状态提醒", reminders, []),
        _section("配置问题（同一人同一类跨周期只算一次）", setup, [s["text"] for s in setup.items]),
        _section("未绑定账号", unbound, [f"待处理 {unbound.count} 个：{unbound_names}"] if unbound.count else []),
    ]
    basis = "\n".join(sec for sec in sections if sec) or "各类都已查过，没有要补充的明细。"
    if dept_path:
        basis += "\n部门筛选只作用于异常待复核和配置问题；未绑定账号不分部门，这里是全公司的；周期提醒与部门无关。"
    if wecom_side:
        shown = "、".join(wecom_side[:_TOP]) + ("…" if len(wecom_side) > _TOP else "")
        basis += (f"\n企微那边要改的：{len(wecom_side)} 人（不计入待办）：{shown}；"
                  f"企微规则名和这里的分配对不上，要在企微后台改，明细用 hrc_list_setup_issues（type={_WECOM_SIDE}）按周期看。")

    steps = []
    if issues.count:
        steps.append("异常待复核按周期用 hrc_list_period_issues：按类型看人不带 view，看某人用 employee + view=days；补卡要赶在截止前；"
                     + CONFIRM_HINT.rstrip("。"))
    if reminders.count:
        steps.append("周期提醒用 hrc_get_period_status 看详情；"
                     + ("打卡没导或不齐的先用 hrc_bulk_import 补导；" if any(r["kind"] == "punch" for r in reminders.items) else "")
                     + "数字过时要重算用 hrc_recalculate，重算前先问 HR"
                     + ("；" + CONFIRM_HINT.rstrip("。") if not issues.count and any("未复核" in r["text"] for r in reminders.items) else ""))
    if setup.count:
        steps.append("配置问题用 hrc_list_setup_issues 按周期看明细")
    if unbound.count:
        steps.append("未绑定账号用 hrc_list_unbound_accounts 看明细，绑定前先预览")
    if incomplete:
        steps.append("没取到的部分稍后再问一次，或直接用对应工具查")
    nxt = "；".join(steps) + "。" if steps else "现在不用做什么，有新导入或改了配置后再巡检一次。"
    return ToolOutcome(four_parts(echo, conclusion, basis, nxt), structured)


SPEC = ToolSpec(name="hrc_list_todos", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Periods", handler=run)
