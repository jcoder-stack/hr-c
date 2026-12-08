import re
from datetime import timedelta

from ...backend import HrcApi
from ...changes.resolve import dept_paths
from ...labels import label
from ...periods import Period, parse_periods
from ...text import four_parts
from .. import ToolOutcome
from ..find_employee import _account, _departments
from . import common
from .common import CHAIN, group_names, is_date
from .rules import rule_line, rule_row

NOUN = "员工分组"
PERIOD_RE = re.compile(r"^\d{4}-\d{2}$")


def _md(d: str) -> str:
    return f"{int(d[5:7])}/{int(d[8:10])}"


_CONFLICT_NEXT = "化解冲突：hrc_preview_change 的 assignment_rule_prioritise / assignment_rule_exclude / assignment_batch。"


def _change_next(source: str | None) -> str:
    """规则压不过花名册，来源是花名册时不能把人引去改规则。"""
    if source == "花名册":
        return "要换组：在 HR 花名册里改这个人的考勤组后重导那个月（【企微导入】→【HR 花名册】），或用手工分配压过（hrc_preview_change 的 assignment_batch）。规则压不过花名册。"
    return "要换组：hrc_preview_change（assignment_batch 手工指定，或改规则）。"


async def _explain_on(api: HrcApi, token: str, emp: dict, on: str) -> tuple[str, dict]:
    """某一天在哪个组、为什么：以那天实际排出来的排班行为准，再用现行配置推算对照。"""
    is_today = on == common.today()
    rows = await api.list_schedules(token, emp["id"], on, on)
    row = next((r for r in rows if (r.get("date") or "")[:10] == on and r.get("attendanceGroupId")), None)
    resolved = await api.resolve_schedule(token, emp["id"], on) or {}
    picked = row or resolved
    gid = picked.get("attendanceGroupId"); src = picked.get("assignmentSource")
    group = source = rule = manual = roster = None
    if gid:
        group = (await api.get_group(token, gid))["name"]; source = label("assignment_source", src)
        assignments = await api.list_assignments(token, emp["id"], on)
        if src in (0, "Manual"):
            manual = next((a for a in assignments if a.get("source") in (0, "Manual")), None)
        elif src in (4, "Roster"):
            roster = next((a for a in assignments if a.get("source") in (4, "Roster")), None)
        elif src in (1, 3, "DepartmentRule", "TagRule"):
            a = next((a for a in assignments if a.get("ruleId")), None)
            if a:
                depts = dept_paths(await api.list_all_departments(token))
                # 只认排班行自己的组：规则指向的组可能与那天实际的组不同（配置后来改过），名字另取
                raw = await api.get_rule(token, a["ruleId"])
                rule_group = raw.get("attendanceGroupId")
                known_groups = {gid: group, **(await group_names(api, token, {rule_group}) if rule_group and rule_group != gid else {})}
                rule = rule_row(raw, depts, known_groups)
    current_gid = resolved.get("attendanceGroupId")
    current = group if current_gid == gid else (await api.get_group(token, current_gid))["name"] if current_gid else None
    if group is None:
        conclusion = f"{'今天' if is_today else '这天'}没有生效的考勤组分配。"
    else:
        why = {"手工分配": f"手工分配压过一切规则（{manual.get('effectiveDate') if manual else '?'} 起" + (f"至 {manual.get('expiryDate')}" if manual and manual.get("expiryDate") else "，不失效") + "）",
               "花名册": "来自 HR 花名册（" + (f"{roster.get('effectiveDate')} 起" + (f"至 {roster.get('expiryDate')}" if roster.get("expiryDate") else "") if roster else "生效区间未知") + "），压过标签规则和部门规则",
               "标签规则": f"命中标签规则「{rule['target']}」（优先级 {rule['priority']}）" if rule else "命中标签规则",
               "部门规则": f"命中部门规则「{rule['target']}」（优先级 {rule['priority']}" + ("，含下级" if rule and rule["includeSubDepartments"] else "") + "）" if rule else "命中部门规则",
               "默认组": "没有任何分配或规则命中，落到默认考勤组"}.get(source or "", "")
        conclusion = f"{'目前' if is_today else on + ' '}在「{group}」，来源是{source}：{why}。"
    # 排班行是当时按当时配置排出来的；配置后来改过而那天没重排，两边就会对不上，HR 要知道差在哪
    if row and current_gid != gid:
        conclusion += f"按现在的配置重新排会变成「{current}」。" if current else "按现在的配置重新排就没有考勤组了。"
    if not row:
        conclusion = f"{'今天' if is_today else '这天'}还没排班，按现行配置推算：" + conclusion
    part = {"date": on, "scheduled": row is not None, "group": group, "source": source, "rule": rule, "currentConfigGroup": current,
            "manual": manual and {"effectiveDate": manual.get("effectiveDate"), "expiryDate": manual.get("expiryDate")},
            "roster": roster and {"effectiveDate": roster.get("effectiveDate"), "expiryDate": roster.get("expiryDate")}}
    return conclusion, part


async def _segments(api: HrcApi, token: str, emp: dict, p: Period) -> list[dict]:
    """按天读排班行，同组同来源的连续日子并成一段；没排班的日子单列，不当成换组。"""
    rows = {(r.get("date") or "")[:10]: r for r in await api.list_schedules(token, emp["id"], p.date_from.isoformat(), p.date_to.isoformat()) if r.get("attendanceGroupId")}
    names = await group_names(api, token, {r["attendanceGroupId"] for r in rows.values()})
    segs: list[dict] = []
    d = p.date_from
    while d <= p.date_to:
        r = rows.get(d.isoformat())
        group, source = (names[r["attendanceGroupId"]], label("assignment_source", r.get("assignmentSource"))) if r else (None, None)
        if segs and (segs[-1]["group"], segs[-1]["source"]) == (group, source):
            segs[-1]["to"] = d.isoformat()
        else:
            segs.append({"from": d.isoformat(), "to": d.isoformat(), "group": group, "source": source})
        d += timedelta(days=1)
    return segs


def _segment_text(s: dict) -> str:
    span = _md(s["from"]) if s["from"] == s["to"] else f"{_md(s['from'])}–{_md(s['to'])}"
    return f"{span}「{s['group']}」（{s['source']}）" if s["group"] else f"{span} 没有排班"


async def _employee_period(api: HrcApi, token: str, emp: dict, code: str) -> ToolOutcome:
    who = f"{emp['name']} / {_account(emp) or '无账号'}"
    p = next((x for x in parse_periods(await api.list_periods(token)) if x.code == code), None)
    if p is None:
        return ToolOutcome(four_parts(f"{who}，{code} 周期", f"没有「{code}」这个周期。", "按系统里登记的周期查过。", "确认周期编码（YYYY-MM），或改用 date 问某一天。"),
                           {"what": "employee", "outcome": "no_period", "employeeId": emp["id"], "period": code, "segments": [], "candidates": []})
    segs = await _segments(api, token, emp, p)
    grouped = [s for s in segs if s["group"]]
    if not grouped:
        conclusion = f"{code} 周期里还没有任何排班。"
    elif len(segs) == 1:
        conclusion = f"{code} 整个周期都在「{segs[0]['group']}」（{segs[0]['source']}）。"
    else:
        conclusion = f"{code} 周期里分 {len(segs)} 段：" + "；".join(_segment_text(s) for s in segs) + "。"
    basis = f"按当期每天已生成的排班行合并：同组同来源的连续日子算一段，没排班的日子单列，不算换组。判定顺序 {CHAIN}。"
    nxt = "要看某一天为什么在那个组，带 date 再问一次。" + _change_next("花名册" if any(s["source"] == "花名册" for s in segs) else None)
    return ToolOutcome(four_parts(f"{who}，{code} 周期（{p.date_from.isoformat()} 至 {p.date_to.isoformat()}），截至 {common.today()}", conclusion, basis, nxt),
                       {"what": "employee", "outcome": "found", "employeeId": emp["id"], "name": emp["name"], "account": _account(emp),
                        "period": code, "segments": segs, "candidates": []})


async def _employee(api, token, query, *, on: str, period: str | None) -> ToolOutcome:
    emps = await api.list_employees(token, filter=query, status=None)
    exact = [e for e in emps if _account(e) == query]
    emps = exact or emps
    if not emps:
        return ToolOutcome(four_parts(f"你问的是「{query}」", "没有找到这个人。", "按姓名与企微账号都查过。", "确认写法或改用账号。"), {"what": "employee", "outcome": "none", "candidates": []})
    if len(emps) > 1:
        cands = [{"employeeId": e["id"], "name": e["name"], "account": _account(e)} for e in emps]
        return ToolOutcome(four_parts(f"你问的是「{query}」", f"有 {len(cands)} 个人对得上，我不替你挑：" + "、".join(f"{c['name']} / {c['account']}" for c in cands), "按姓名或账号部分匹配。", "说账号最准。"),
                           {"what": "employee", "outcome": "multiple", "candidates": cands})
    emp = emps[0]
    if period:
        return await _employee_period(api, token, emp, period)
    conclusion, part = await _explain_on(api, token, emp, on)
    conflict = any(x.get("employeeId") == emp["id"] for x in await api.list_scenarios(token, "RuleConflict"))
    if conflict:
        conclusion += ("有**规则冲突**：多条同档部门规则指向不同考勤组，系统不替你择一，所以没有部门规则分配。" if part["group"] is None
                       else "另外此人有规则冲突，部门规则那一层没有产生分配。")
    my_dept_paths = _departments(emp)
    # 此人各部门上挂着哪些规则：多部门的人要逐个部门说清
    depts = dept_paths(await api.list_all_departments(token))
    mine = {d["departmentId"] for d in emp.get("departments", [])}
    dept_rule_dicts = [r for r in await api.list_rules(token) if r.get("departmentId") in mine]
    dept_groups = await group_names(api, token, {r.get("attendanceGroupId") for r in dept_rule_dicts if r.get("attendanceGroupId")})
    dept_rules = [rule_row(r, depts, dept_groups) for r in dept_rule_dicts]
    structured = {"what": "employee", "outcome": "found", "employeeId": emp["id"], "name": emp["name"], "account": _account(emp), "departments": my_dept_paths,
                  **part, "conflict": conflict, "departmentRules": dept_rules, "candidates": []}
    source = part["source"]
    basis = f"判定顺序 {CHAIN}。部门：{'；'.join(my_dept_paths) or '无'}。" + ("挂在这些部门上的规则：" + "；".join(rule_line(r) for r in dept_rules) if dept_rules else "这些部门上没有部门规则。")
    nxt = _CONFLICT_NEXT if conflict and source != "花名册" else _change_next(source)
    echo = f"{emp['name']} / {_account(emp) or '无账号'}，查 {on} 的分组（截至 {common.today()}）"
    return ToolOutcome(four_parts(echo, conclusion, basis, nxt), structured)


async def read(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    query = (arguments.get("query") or "").strip()
    if not query:
        return ToolOutcome("what=employee 时要给 query（姓名或账号）。", {"what": "employee", "outcome": "bad_input"}, is_error=True)
    on = (arguments.get("date") or "").strip(); period = (arguments.get("period") or "").strip()
    if on and period:
        return ToolOutcome("date 和 period 只能给一个：问某一天给 date，问某个周期给 period。", {"what": "employee", "outcome": "bad_input"}, is_error=True)
    if on and not is_date(on):
        return ToolOutcome(f"date 要写成 YYYY-MM-DD，收到的是「{on}」。", {"what": "employee", "outcome": "bad_input"}, is_error=True)
    if period and not PERIOD_RE.match(period):
        return ToolOutcome(f"period 要写成 YYYY-MM，收到的是「{period}」。", {"what": "employee", "outcome": "bad_input"}, is_error=True)
    return await _employee(api, token, query, on=on or common.today(), period=period or None)
