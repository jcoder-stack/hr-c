from ...backend import HrcApi
from ...changes.resolve import dept_paths
from .. import ToolOutcome
from .common import listing, name_filter

NOUN = "标签"
MEMBERS_SHOWN = 30


async def _direct_members(api: HrcApi, token: str, tag_id: str, depts: dict[str, str]) -> tuple[list[dict], int]:
    out = []
    all_rows = (await api.get_tag_members(token, tag_id)).get("rows", [])
    for r in all_rows[:MEMBERS_SHOWN]:
        if r.get("employeeId"):
            out.append({"kind": "employee", "name": r.get("employeeName"), "account": r.get("weComAccount")})
        else:
            out.append({"kind": "department", "path": depts.get(r.get("departmentId") or "", r.get("departmentName")), "includeSubDepartments": bool(r.get("includeSubDepartments"))})
    return out, len(all_rows)


def _member_text(m: dict) -> str:
    if m["kind"] == "employee":
        return f"{m['name']} / {m['account'] or '无企微账号'}"
    return f"部门「{m['path']}」" + ("（含下级）" if m["includeSubDepartments"] else "")


def _line(r: dict) -> str:
    members = (f"；直接成员：{'、'.join(_member_text(m) for m in r['directMembers'])}" + (f" 等共 {r['directMemberRows']} 条" if r["directMemberRows"] > len(r["directMembers"]) else "")
               if r["directMembers"] else "；没有直接成员行")
    return f"{r['name']}（{'在用' if r['active'] else '已停用'}）：{r['members']} 名成员，{r['rules']} 条规则指向它" + (f"；{r['description']}" if r["description"] else "") + members


async def read(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    query = arguments.get("query") or ""
    match = name_filter(query)
    rows = [{"id": t["id"], "name": t.get("name"), "active": t.get("isActive"), "members": t.get("memberCount"), "rules": t.get("ruleCount"), "description": t.get("description")}
            for t in await api.list_tags(token) if match(t.get("name"))]
    depts = dept_paths(await api.list_all_departments(token)) if rows else {}
    for r in rows:
        r["directMembers"], r["directMemberRows"] = await _direct_members(api, token, r["id"], depts)
    return listing("tags", NOUN, query, rows, [_line(r) for r in rows])
