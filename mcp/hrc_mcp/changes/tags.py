from datetime import datetime
from zoneinfo import ZoneInfo

from ..backend import BackendError
from . import ChangeKind, PreviewResult, register, resolve
from .render import render_expansion

TAG_IN_USE = "Attendance:010310"
TAG_INACTIVE = "Attendance:010313"
TENANT_TZ = ZoneInfo("Asia/Shanghai")


async def preview_tag_create(api, token, p, periods):
    return PreviewResult("影响面为空：这是一个新标签，还没有成员，也没有规则指向它。", {"changes": [], "conflicts": [], "months": {"open": [], "closed": []}},
                         {"name": p["name"], "description": p.get("description"), "isActive": True})

async def execute_tag_create(api, token, payload):
    return await api.create_tag(token, payload)


async def _live_rules_on(api, token, tag_id) -> list[dict]:
    # 停用拒绝的话术说的是「今天或将来仍生效」，已过期的规则不该拿来吓唬 HR
    today = datetime.now(TENANT_TZ).date().isoformat()
    return [r for r in await api.list_rules(token) if r.get("tagId") == tag_id and (not r.get("expiryDate") or r["expiryDate"][:10] >= today)]


async def preview_tag_update(api, token, p, periods):
    tag = await resolve.tag(api, token, p["tag"])
    body = {"name": p.get("name", tag.get("name")), "description": p.get("description", tag.get("description")), "isActive": p.get("is_active", tag.get("isActive", True))}
    try:
        plan = await api.preview_tag_update(token, tag["id"], body)
    except BackendError as err:
        if err.code == TAG_IN_USE:
            # 停用不关分配：规则还在就照常给人出分配，标签只是从列表里消失。所以后端拒绝，这里说清先处理哪些规则
            rules = await _live_rules_on(api, token, tag["id"])
            groups = {g["id"]: g.get("name") for g in await api.list_groups(token)}
            listing = "\n".join(f"  - 「{tag['name']}」→ {groups.get(r.get('attendanceGroupId'), r.get('attendanceGroupId'))}，{r.get('effectiveDate')} 起" + (f"至 {r['expiryDate']}" if r.get("expiryDate") else "（不失效）") for r in rules)
            text = (f"停用「{tag['name']}」**会被拒绝**：还有 {len(rules)} 条今天或将来仍生效的规则指向它。停用并不会关掉这些规则的分配——这群人还会按规则排班，HR 却会以为已经不归它管，所以系统不放行。\n{listing}\n"
                    "要先做其中一件：让这些规则到期（assignment_rule_update 改 expiry_date，用 rule 描述那条规则）、把规则改指别的标签（assignment_rule_update 改 target_tag），或在 HR.C 界面撤掉规则（撤销我不能替你做）。")
            return PreviewResult(text, {"refused": True, "liveRules": [{"ruleId": r["id"], "group": groups.get(r.get("attendanceGroupId")), "effectiveDate": r.get("effectiveDate"), "expiryDate": r.get("expiryDate")} for r in rules]},
                                 {}, blocked=True, block_reason="refused")
        raise
    text, s = render_expansion(plan, periods)
    return PreviewResult(("改名 / 描述 / 启用不改成员，影响面为空。" if not s["changes"] else "") + text, s, {"tagId": tag["id"], **body})

async def execute_tag_update(api, token, payload):
    payload = dict(payload); tag_id = payload.pop("tagId")
    return await api.update_tag(token, tag_id, payload)


async def preview_add_employees(api, token, p, periods):
    tag = await resolve.tag(api, token, p["tag"]); emps = await resolve.employees(api, token, list(p.get("employees") or []))
    plan = await api.preview_tag_add_employees(token, tag["id"], [e["id"] for e in emps])
    text, s = render_expansion(plan, periods)
    return PreviewResult(f"把 {'、'.join(e['name'] for e in emps)} 加进标签「{tag['name']}」。" + text, s, {"tagId": tag["id"], "employeeIds": [e["id"] for e in emps]}, blocked=bool(s["conflicts"]))

async def execute_add_employees(api, token, payload):
    return await api.tag_add_employees(token, payload["tagId"], payload["employeeIds"])


async def preview_add_department(api, token, p, periods):
    tag = await resolve.tag(api, token, p["tag"]); dept = await resolve.department(api, token, p["department"]); sub = bool(p.get("include_sub_departments", False))
    plan = await api.preview_tag_add_department(token, tag["id"], dept["id"], sub)
    text, s = render_expansion(plan, periods)
    return PreviewResult(f"把部门「{dept['path']}」{'（含下级）' if sub else ''}加进标签「{tag['name']}」。" + text, s, {"tagId": tag["id"], "departmentId": dept["id"], "includeSubDepartments": sub}, blocked=bool(s["conflicts"]))

async def execute_add_department(api, token, payload):
    return await api.tag_add_department(token, payload["tagId"], payload["departmentId"], payload["includeSubDepartments"])


async def _why_not_direct(api, token, tag: dict, emp: dict, dept_rows: list[dict]) -> str:
    """区分「根本不在标签里」与「靠部门行带进来」：后者要移出的是那条部门行，不是这个人。"""
    depts = await api.list_all_departments(token)
    parents = {d["id"]: d.get("parentId") for d in depts}
    paths = resolve.dept_paths(depts)
    mine = {d["departmentId"] for d in emp.get("departments") or []}
    covering = []
    for row in dept_rows:
        exact = row["departmentId"] in mine
        below = row.get("includeSubDepartments") and any(_is_under(m, row["departmentId"], parents) for m in mine)
        if exact or below:
            covering.append(f"「{paths.get(row['departmentId'], row.get('departmentName'))}」")
    if covering:
        return f"{emp['name']} 是靠部门行{'、'.join(covering)}带进来的，不是直接成员，要移出请移出那条部门行"
    return f"{emp['name']} 不在标签「{tag['name']}」里"


def _is_under(dept_id: str, ancestor_id: str, parents: dict) -> bool:
    cur, guard = parents.get(dept_id), 0
    while cur and guard < 20:
        if cur == ancestor_id:
            return True
        cur, guard = parents.get(cur), guard + 1
    return False


async def preview_remove_member(api, token, p, periods):
    tag = await resolve.tag(api, token, p["tag"])
    emps = await resolve.employees(api, token, list(p.get("employees") or []))
    depts = [await resolve.department(api, token, d) for d in (p.get("departments") or [])]
    if not emps and not depts:
        raise KeyError("employees 或 departments")
    rows = (await api.get_tag_members(token, tag["id"])).get("rows", [])
    member_ids: list[str] = []
    missing: list[str] = []
    reasons: list[str] = []
    dept_rows = [r for r in rows if r.get("departmentId")]
    for e in emps:
        hit = [r["id"] for r in rows if r.get("employeeId") == e["id"]]
        member_ids += hit
        if not hit:
            missing.append(e["name"])
            reasons.append(await _why_not_direct(api, token, tag, e, dept_rows))
    for d in depts:
        hit = [r["id"] for r in rows if r.get("departmentId") == d["id"]]
        member_ids += hit
        if not hit:
            missing.append(f"部门「{d['path']}」")
            reasons.append(f"部门「{d['path']}」不是标签「{tag['name']}」的成员行")
    if missing:
        text = ("这些没法移出：" + "；".join(reasons) + "。一次移出只要有一个对不上，整批都不会执行。")
        return PreviewResult(text, {"refused": True, "notDirectMembers": missing}, {}, blocked=True, block_reason="refused",
                             refuse_basis="系统要求这一批里的每个成员都是该标签的直接成员。", refuse_next="去掉或改正上面列出的，再来预览。")
    what = "、".join([e["name"] for e in emps] + [f"部门「{d['path']}」" for d in depts])
    plan = await api.preview_tag_remove_members(token, tag["id"], member_ids)
    text, s = render_expansion(plan, periods)
    return PreviewResult(f"把 {what} 移出标签「{tag['name']}」。移出后由曾让位的低优先级标签规则、部门规则或默认组接手；下面列出的「新建分配」就是接手的落点，没有新建的就是掉出考勤。" + text, s,
                         {"tagId": tag["id"], "memberIds": member_ids}, blocked=bool(s["conflicts"]))

async def execute_remove_member(api, token, payload):
    return await api.tag_remove_members(token, payload["tagId"], payload["memberIds"])


register(ChangeKind("tag_create", "Attendance.EmployeeTags.Create", preview_tag_create, execute_tag_create, "name, description?"))
register(ChangeKind("tag_update", "Attendance.EmployeeTags.Update", preview_tag_update, execute_tag_update, "tag, name?, description?, is_active?"))
register(ChangeKind("tag_add_employees", "Attendance.EmployeeTags.Update", preview_add_employees, execute_add_employees, "tag, employees[]"))
register(ChangeKind("tag_add_department", "Attendance.EmployeeTags.Update", preview_add_department, execute_add_department, "tag, department, include_sub_departments?"))
register(ChangeKind("tag_remove_member", "Attendance.EmployeeTags.Update", preview_remove_member, execute_remove_member, "tag, employees[]?, departments[]?（至少给一个；一次预览、一次提交，只能移出直接成员）"))
