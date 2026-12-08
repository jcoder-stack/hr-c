from datetime import datetime

from ..days import TENANT_TZ
from . import ChangeKind, PreviewResult, register, resolve
from .render import render_expansion, render_landing


async def _hit_rule(api, token, raw: dict, lead: str = "命中的规则") -> str:
    """复述命中的那条规则，措辞与 hrc_describe_config 的规则行一致。"""
    from ..tools.describe.rules import rule_line as _rule_line, rule_row as _rule_row
    depts = resolve.dept_paths(await api.list_all_departments(token))
    groups = {g["id"]: g.get("name") for g in await api.list_groups(token)}
    if raw.get("tagId") and not raw.get("tagName"):
        raw = {**raw, "tagName": next((t.get("name") for t in await api.list_tags(token) if t["id"] == raw["tagId"]), None)}
    return lead + "：" + _rule_line({**_rule_row(raw, depts, groups), "excludedCount": 0}) + "。\n"


def _landing_line(structured: dict) -> str:
    landing = render_landing(structured["changes"])
    return landing + "\n" if landing else ""


async def _rule_body(api, token, p: dict, current: dict | None) -> dict:
    """把 HR 说的名字换成 id，其余字段取现值（更新）或默认（新建）。"""
    body = dict(current or {"priority": 0, "includeSubDepartments": False, "expiryDate": None, "excludedEmployeeIds": []})
    if "attendance_group" in p: body["attendanceGroupId"] = (await resolve.group(api, token, p["attendance_group"]))["id"]
    if p.get("target_tag"): body["tagId"] = (await resolve.tag(api, token, p["target_tag"]))["id"]; body["departmentId"] = None
    if p.get("target_department"): body["departmentId"] = (await resolve.department(api, token, p["target_department"]))["id"]; body["tagId"] = None
    for src, dst in (("include_sub_departments", "includeSubDepartments"), ("effective_date", "effectiveDate"), ("expiry_date", "expiryDate"), ("priority", "priority")):
        if src in p: body[dst] = p[src]
    keep = ("attendanceGroupId", "departmentId", "tagId", "priority", "includeSubDepartments", "effectiveDate", "expiryDate", "excludedEmployeeIds")
    return {k: body.get(k) for k in keep}


async def preview_create(api, token, p, periods):
    body = await _rule_body(api, token, p, None)
    plan = await api.preview_rule(token, {**body, "id": None})
    text, s = render_expansion(plan, periods)
    return PreviewResult(text, s, body, blocked=bool(s["conflicts"]))

async def execute_create(api, token, payload):
    return await api.create_rule(token, payload)

async def preview_update(api, token, p, periods):
    current = await resolve.rule_by_description(api, token, p["rule"])
    body = await _rule_body(api, token, p, current)
    plan = await api.preview_rule(token, {**body, "id": current["id"]})
    text, s = render_expansion(plan, periods)
    return PreviewResult(await _hit_rule(api, token, current) + _landing_line(s) + text, s, {"ruleId": current["id"], **body}, blocked=bool(s["conflicts"]))

async def execute_update(api, token, payload):
    payload = dict(payload); rule_id = payload.pop("ruleId")
    return await api.update_rule(token, rule_id, payload)

async def _side(api, token, desc: dict, field: str) -> dict:
    """排序涉及两条规则，哪一边有歧义要告诉模型，否则选定的 ruleId 会填错位置。"""
    try:
        return await resolve.rule_by_description(api, token, desc)
    except resolve.RuleAmbiguous as err:
        err.field = field
        raise


async def preview_prioritise(api, token, p, periods):
    rule = await _side(api, token, p["rule"], "rule")
    below = await _side(api, token, p["below"], "below")
    if rule["id"] == below["id"]:
        raise resolve.ResolveError("要排上去的和要排到下面的是同一条规则")
    if bool(rule.get("tagId")) != bool(below.get("tagId")):
        # 标签规则与部门规则不互相裁决：两条分配并存，按来源择一，只有同类规则之间才排先后
        raise resolve.ResolveError("标签规则和部门规则之间不排先后：同一个人同时落在两类规则下时，系统按来源择一（标签规则优先于部门规则），"
                                   "排序只在同类规则之间做。要让部门规则那边生效，改用手工分配，或把这个人从标签规则里排除")
    plan = await api.preview_prioritise(token, rule["id"], below["id"])
    text, s = render_expansion(plan, periods)
    both = await _hit_rule(api, token, rule, "要排上去的规则") + await _hit_rule(api, token, below, "被压在下面的规则")
    return PreviewResult(both + "把规则排到对方之上（新优先级由系统算为对方 + 1）。" + text, s, {"ruleId": rule["id"], "belowRuleId": below["id"]}, blocked=bool(s["conflicts"]))

async def execute_prioritise(api, token, payload):
    return await api.prioritise(token, payload["ruleId"], payload["belowRuleId"])

def _names(emps: list[dict]) -> str:
    return "、".join(e["name"] for e in emps)


async def _preview_exclusion_change(api, token, p, periods, *, exclude: bool):
    current = await resolve.rule_by_description(api, token, p["rule"])
    emps = list({e["id"]: e for e in await resolve.employees(api, token, p["employees"])}.values())
    members = await api.rule_members(token, current["id"])
    existing = list(current.get("excludedEmployeeIds") or [])
    pre_note = ""
    if exclude:
        covered = {m["employeeId"] for m in (members.get("assigned") or []) + (members.get("excluded") or [])}
        outside = [e for e in emps if e["id"] not in covered]
        today = datetime.now(TENANT_TZ).date().isoformat()
        in_effect = (current.get("effectiveDate") or "") <= today and (not current.get("expiryDate") or current["expiryDate"] >= today)
        if outside and not in_effect:
            pre_note = "这条规则今天还没生效（或已到期），覆盖范围要到生效后才能核对。"
        elif outside:
            text = f"{_names(outside)} 不在这条规则管的人里，没法排除。先确认是不是说错了人或规则。"
            return PreviewResult(text, {"refused": True, "outsideRule": [e["name"] for e in outside]}, {}, blocked=True, block_reason="refused",
                                 refuse_basis="排除只对这条规则覆盖的人有意义。", refuse_next="换成这条规则管着的人，或改用别的规则再预览。")
        skipped = [e for e in emps if e["id"] in existing]
        new_ids = existing + [e["id"] for e in emps if e["id"] not in existing]
        note = f"{_names(skipped)} 已经被这条规则排除，不重复处理。" if skipped else ""
        head = f"把 {_names([e for e in emps if e not in skipped])} 从这条规则排除。" if len(skipped) < len(emps) else ""
        nothing = "这些人都已经被这条规则排除，没有变化。" if len(skipped) == len(emps) else ""
    else:
        skipped = [e for e in emps if e["id"] not in existing]
        drop = {e["id"] for e in emps}
        new_ids = [i for i in existing if i not in drop]
        note = f"{_names(skipped)} 本来就没有被这条规则排除，不重复处理。" if skipped else ""
        head = f"让 {_names([e for e in emps if e not in skipped])} 回到这条规则。" if len(skipped) < len(emps) else ""
        nothing = "这些人本来都没有被这条规则排除，没有变化。" if len(skipped) == len(emps) else ""
    if nothing:
        return PreviewResult(nothing, {"unchanged": True}, {}, blocked=True, block_reason="unchanged")
    body = await _rule_body(api, token, {}, current)
    body["excludedEmployeeIds"] = new_ids
    plan = await api.preview_rule(token, {**body, "id": current["id"]})
    text, s = render_expansion(plan, periods)
    if exclude and (held := _all_held_elsewhere([e for e in emps if e not in skipped], s["changes"])):
        sources = "、".join(dict.fromkeys(src for _, src in held))
        text = f"{_names([e for e, _ in held])} 由{sources}决定，把这些人从这条规则排除不会改变各自的组。"
        return PreviewResult(text, {"refused": True, "heldBy": [{"name": e["name"], "source": src} for e, src in held]}, {}, blocked=True, block_reason="refused",
                             refuse_basis="手工分配优先于花名册，花名册优先于规则；被更高来源管着的人，规则怎么改都不影响这些人归哪个组。",
                             refuse_next="先问 HR 想达到什么：要换组请改花名册或用手工分配；排除本身不会让这些人换组。")
    return PreviewResult(await _hit_rule(api, token, current) + pre_note + head + note + "\n" + (_landing_line(s) if exclude else "") + text, s, {"ruleId": current["id"], **body}, blocked=bool(s["conflicts"]))


def _all_held_elsewhere(named: list[dict], changes: list[dict]) -> list[tuple[dict, str]]:
    """点名的人在预览里每一行都被花名册或手工分配整段压着时，返回每人与压着此人的来源；有一人会真的变化就返回空。"""
    held = []
    for e in named:
        rows = [c for c in changes if c["employeeId"] == e["id"]]
        if not rows or not all(c["fullyShadowed"] for c in rows):
            return []
        held.append((e, "手工分配" if any(c["shadowedBy"] == "手工分配" for c in rows) else rows[0]["shadowedBy"]))
    return held


async def preview_exclude(api, token, p, periods):
    return await _preview_exclusion_change(api, token, p, periods, exclude=True)

async def preview_include(api, token, p, periods):
    return await _preview_exclusion_change(api, token, p, periods, exclude=False)

execute_exclude = execute_include = execute_update


register(ChangeKind("assignment_rule_create", "Attendance.Assignments.Create", preview_create, execute_create,
                    "attendance_group, target_tag | target_department, include_sub_departments?, effective_date, expiry_date?, priority?"))
register(ChangeKind("assignment_rule_update", "Attendance.Assignments.Update", preview_update, execute_update, "rule: {department|tag, group, effective_on?} + 任意上述字段"))
register(ChangeKind("assignment_rule_prioritise", "Attendance.Assignments.Update", preview_prioritise, execute_prioritise, "rule, below（都是 {department|tag, group, effective_on?}，rule 排到 below 之上）"))
register(ChangeKind("assignment_rule_exclude", "Attendance.Assignments.Update", preview_exclude, execute_exclude,
                    "rule: {department|tag, group, effective_on?}, employees: [姓名或企微账号, ...]（一次可排除多人，已有的排除名单保留）"))
register(ChangeKind("assignment_rule_include", "Attendance.Assignments.Update", preview_include, execute_include,
                    "rule: {department|tag, group, effective_on?}, employees: [姓名或企微账号, ...]（把被排除的人加回规则，其余排除名单保留）"))
