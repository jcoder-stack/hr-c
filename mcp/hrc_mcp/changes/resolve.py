from ..backend import HrcApi
from ..tools.find_employee import _account

# 技术上限：候选只为让 HR 认出想找的部门，不是业务口径
_CANDIDATES = 8


class ResolveError(Exception):
    """名字解析失败：找不到或有歧义。工具层把它变成「停下等 HR 说清」，不猜。"""


async def employee(api: HrcApi, token: str, query: str) -> dict:
    q = (query or "").strip()
    hits = await api.list_employees(token, filter=q, status=None) if q else []
    exact = [e for e in hits if _account(e) == q]
    hits = exact or hits
    if not hits:
        raise ResolveError(f"没有找到「{q}」这个人（按姓名与企微账号都查过）")
    if len(hits) > 1:
        raise ResolveError(f"「{q}」有 {len(hits)} 个人对得上，我不替你挑：" + "、".join(f"{e['name']} / {_account(e) or '无账号'}" for e in hits) + "。说账号最准。")
    return hits[0]


async def employees(api: HrcApi, token: str, queries: list[str]) -> list[dict]:
    return [await employee(api, token, q) for q in queries]


def _unique(items: list[dict], noun: str, query: str, key=lambda x: x.get("name")) -> dict:
    q = query.strip().lower()
    exact = [x for x in items if (key(x) or "").lower() == q]
    part = exact or [x for x in items if q in (key(x) or "").lower()]
    if not part:
        names = [key(x) or "" for x in items if key(x)]
        shown = "、".join(names[:30]) + (f" 等 {len(names)} 个" if len(names) > 30 else "")
        raise ResolveError(f"没有找到叫「{query}」的{noun}" + (f"。现有的{noun}：{shown}" if names else ""))
    if len(part) > 1:
        raise ResolveError(f"「{query}」匹配到 {len(part)} 个{noun}：" + "、".join(key(x) or "" for x in part) + "。请说全名。")
    return part[0]


async def group(api: HrcApi, token: str, name: str) -> dict:
    return _unique(await api.list_groups(token), "考勤组", name, key=lambda g: g.get("name") or g.get("code"))


async def tag(api: HrcApi, token: str, name: str) -> dict:
    return _unique(await api.list_tags(token), "标签", name)


async def shift(api: HrcApi, token: str, name: str) -> dict:
    return _unique(await api.list_shifts(token), "班次", name, key=lambda s: s.get("name") or s.get("code"))


def dept_paths(depts: list[dict]) -> dict[str, str]:
    by_id = {d["id"]: d for d in depts}

    def path(d):
        parts, cur, guard = [], d, 0
        while cur and guard < 20:
            parts.append(cur.get("name", "")); cur = by_id.get(cur.get("parentId") or ""); guard += 1
        parts.reverse()
        return "/".join(parts[1:] or parts)

    return {d["id"]: path(d) for d in depts}


def subtree(depts: list[dict], root_id: str) -> set[str]:
    """root_id 及其全部下级部门的 id。"""
    ids, frontier = {root_id}, [root_id]
    while frontier:
        children = [d["id"] for d in depts if d.get("parentId") in frontier and d["id"] not in ids]
        ids.update(children)
        frontier = children
    return ids


async def department(api: HrcApi, token: str, name_or_path: str) -> dict:
    depts = await api.list_all_departments(token)
    paths = dept_paths(depts)
    q = name_or_path.strip().strip("/")
    by_path = [d for d in depts if paths[d["id"]] == q]
    if len(by_path) == 1:
        return {**by_path[0], "path": paths[by_path[0]["id"]]}
    leaf = [d for d in depts if (d.get("name") or "") == q]
    if len(leaf) == 1:
        return {**leaf[0], "path": paths[leaf[0]["id"]]}
    if len(leaf) > 1:
        raise ResolveError(f"「{q}」有 {len(leaf)} 个同名部门：" + "、".join(paths[d["id"]] for d in leaf) + "。请说完整路径。")
    ql = q.lower()
    # 名字里带这几个字的比只有路径沾边的更像 HR 要找的，排前面再截断
    in_name = [d for d in depts if ql and ql in (d.get("name") or "").lower()]
    in_path = [d for d in depts if ql and ql in paths[d["id"]].lower() and d not in in_name]
    near = [paths[d["id"]] for d in in_name + in_path]
    if near:
        more = f" 等 {len(near)} 个" if len(near) > _CANDIDATES else ""
        raise ResolveError(f"没有找到部门「{q}」。名字或路径里带这几个字的部门：{'、'.join(near[:_CANDIDATES])}{more}。请说完整路径。")
    raise ResolveError(f"没有找到部门「{q}」")


async def rule(api: HrcApi, token: str, rule_id: str) -> dict:
    return await api.get_rule(token, rule_id)


class RuleAmbiguous(ResolveError):
    """同一目标、同一考勤组下不止一条规则（常见于不同生效期）：把候选交回，让 HR 选一条。"""

    def __init__(self, candidates: list[dict], field: str = "rule"):
        self.candidates = candidates
        self.field = field
        super().__init__(f"对得上的规则有 {len(candidates)} 条，需要 HR 选一条")


def _in_effect(r: dict, on: str) -> bool:
    return (r.get("effectiveDate") or "") <= on and (not r.get("expiryDate") or r["expiryDate"] >= on)


def _span(r: dict) -> str:
    return f"{r.get('effectiveDate')} 起" + (f"至 {r['expiryDate']}" if r.get("expiryDate") else "（不失效）")


async def rule_by_description(api: HrcApi, token: str, desc: dict) -> dict:
    """按「目标 + 考勤组（+ 生效日）」找规则；给了 rule_id 则直达，供模型在候选里选定后使用。"""
    if desc.get("rule_id"):
        return await rule(api, token, desc["rule_id"])
    if bool(desc.get("department")) == bool(desc.get("tag")):
        raise ResolveError("规则要说清目标：给 department（部门）或 tag（标签）其中一个，再加上 group（考勤组）")
    if not desc.get("group"):
        raise ResolveError("规则要说清是哪个考勤组：请补上 group")
    if desc.get("tag"):
        t = await tag(api, token, desc["tag"])
        key, target_id, target = "tagId", t["id"], f"标签「{t.get('name')}」"
    else:
        d = await department(api, token, desc["department"])
        key, target_id, target = "departmentId", d["id"], f"部门「{d['path']}」"
    g = await group(api, token, desc["group"])
    gname = g.get("name") or g.get("code")
    on_target = [r for r in await api.list_rules(token) if r.get(key) == target_id]
    hits = [r for r in on_target if r.get("attendanceGroupId") == g["id"]]
    if desc.get("effective_on"):
        hits = [r for r in hits if _in_effect(r, desc["effective_on"])]
    if len(hits) == 1:
        return hits[0]
    if not hits:
        group_names = {x["id"]: x.get("name") or x.get("code") for x in await api.list_groups(token)}
        have = "；".join(f"{group_names.get(r.get('attendanceGroupId'), '未知考勤组')}，{_span(r)}" + ("，含下级部门" if r.get("includeSubDepartments") else "") for r in on_target)
        raise ResolveError(f"{target}上没有指向「{gname}」" + (f"且在 {desc['effective_on']} 生效" if desc.get("effective_on") else "") + "的规则。"
                           + (f"这个目标上现有的规则：{have}。" if have else "这个目标上目前没有任何规则。"))
    raise RuleAmbiguous([{"ruleId": r["id"], "target": target, "group": gname, "effectiveDate": r.get("effectiveDate"), "expiryDate": r.get("expiryDate"),
                          "includeSubDepartments": bool(r.get("includeSubDepartments")), "priority": r.get("priority", 0)} for r in hits])
