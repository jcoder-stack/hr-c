from ...backend import HrcApi
from ...changes.resolve import dept_paths
from .. import ToolOutcome
from .common import CHAIN, listing, name_filter

NOUN = "分配规则"
EXCLUDED_SHOWN = 20


def rule_row(r: dict, depts: dict[str, str], groups: dict[str, str]) -> dict:
    target = r.get("tagName") if r.get("tagId") else depts.get(r.get("departmentId") or "", "部门 " + str(r.get("departmentId")))
    return {"id": r["id"], "kind": "标签规则" if r.get("tagId") else "部门规则", "target": target, "group": groups.get(r.get("attendanceGroupId") or "", r.get("attendanceGroupId")),
            "priority": r.get("priority", 0), "includeSubDepartments": bool(r.get("includeSubDepartments")), "effectiveDate": r.get("effectiveDate"), "expiryDate": r.get("expiryDate"),
            "excludedCount": len(r.get("excludedEmployeeIds") or [])}


def rule_line(r: dict) -> str:
    return (f"{r['kind']}「{r['target']}」→ {r['group']}，优先级 {r['priority']}，{r['effectiveDate']} 起" + (f"至 {r['expiryDate']}" if r["expiryDate"] else "（不失效）")
            + ("，含下级部门" if r["kind"] == "部门规则" and r["includeSubDepartments"] else "") + (f"，排除 {r['excludedCount']} 人" if r["excludedCount"] else "")
            + (f"：{'、'.join(f'{e['name']} / {e['account'] or '无企微账号'}' for e in r['excluded'])}" + (f" 等 {r['excludedCount']} 人" if r["excludedCount"] > len(r["excluded"]) else "") if r.get("excluded") else ""))


async def _excluded_people(api: HrcApi, token: str, rule_id: str) -> list[dict]:
    members = await api.rule_members(token, rule_id)
    return [{"name": m.get("employeeName"), "account": m.get("weComAccount")}
            for m in (members.get("excluded") or [])[:EXCLUDED_SHOWN]]


async def read(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    query = arguments.get("query") or ""
    match = name_filter(query)
    depts = dept_paths(await api.list_all_departments(token)); groups = {g["id"]: g.get("name") for g in await api.list_groups(token)}
    rows = [rule_row(r, depts, groups) for r in await api.list_rules(token)]
    rows = [r for r in rows if match(r["target"], r["group"])]
    for r in rows:
        r["excluded"] = await _excluded_people(api, token, r["id"]) if r["excludedCount"] else []
    # 分组可以完全不靠规则（花名册、手工分配），规则为空不等于没人被分配
    empty_next = "确认名字，或去掉过滤。" if query else "这个租户靠其它几层分组（" + CHAIN + "），看谁在哪个组用 what=assignments。"
    return listing("rules", NOUN, query, rows, [rule_line(r) for r in rows], empty_next=empty_next)
