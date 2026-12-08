import httpx

from ...backend import BackendError, Forbidden, HrcApi, Unauthorized
from ...changes import resolve
from ...employment import employed_on
from ...labels import label
from ...text import four_parts
from .. import ToolOutcome
from . import common
from .common import CHAIN, is_date

NOUN = "员工分配"
_LAYERS = CHAIN.split(" > ")
_MANUAL = "手工分配"
# 技术上限：只控制文字长度，结构化结果里给全
MANUAL_SHOWN = 50


def _source(a: dict) -> str:
    return label("assignment_source", a.get("source"))


def _rank(source: str) -> int:
    return _LAYERS.index(source) if source in _LAYERS else len(_LAYERS)


def _split(rows: list[dict]) -> tuple[list[dict], list[dict]]:
    """同一个人同一天可能同时有几层分配（如花名册与手工分配），只认判定顺序里最靠前的一层，同层取生效日最晚的；其余算被压住。
    这是照后端 ScheduleGenerator.PickBySource 的判定复述的，后端改了顺序这里要跟着改。"""
    by_emp: dict[str, list[dict]] = {}
    for a in rows:
        by_emp.setdefault(a.get("employeeId"), []).append(a)
    winners, covered = [], []
    for recs in by_emp.values():
        recs = sorted(recs, key=lambda a: a.get("effectiveDate") or "", reverse=True)
        recs.sort(key=lambda a: _rank(_source(a)))
        winners.append(recs[0]); covered.extend(recs[1:])
    return winners, covered


def _group_rows(winners: list[dict], names: dict[str, str]) -> list[dict]:
    rows: dict[str, dict] = {}
    for a in winners:
        gid = a["attendanceGroupId"]
        r = rows.setdefault(gid, {"groupId": gid, "group": names[gid], "people": 0, "bySource": {}})
        r["people"] += 1
        r["bySource"][_source(a)] = r["bySource"].get(_source(a), 0) + 1
    for r in rows.values():
        r["bySource"] = dict(sorted(r["bySource"].items(), key=lambda kv: _rank(kv[0])))
    return sorted(rows.values(), key=lambda r: (-r["people"], r["group"]))


def _manual(winners: list[dict], names: dict[str, str]) -> list[dict]:
    rows = [a for a in winners if _source(a) == _MANUAL]
    rows.sort(key=lambda a: (a.get("expiryDate") is None, a.get("expiryDate") or "", a.get("weComAccount") or ""))
    return [{"employeeId": a.get("employeeId"), "name": a.get("employeeName"), "account": a.get("weComAccount"),
             "group": names[a["attendanceGroupId"]], "effectiveDate": a.get("effectiveDate"), "expiryDate": a.get("expiryDate")} for a in rows]


def _manual_line(m: dict) -> str:
    return (f"{m['name'] or '无姓名'} / {m['account'] or '无企微账号'} →「{m['group']}」，{m['effectiveDate']} 起"
            + (f"至 {m['expiryDate']}" if m["expiryDate"] else "，不失效"))


async def _default_group(api: HrcApi, token: str, names: dict[str, str]) -> tuple[bool | None, str | None]:
    """默认考勤组只用来交代「数不到的人去了哪」；设置读不到不影响盘点主体。返回（是否设了，组名），读不到时是否设了为 None。"""
    try:
        gid = (await api.get_settings(token) or {}).get("defaultAttendanceGroupId")
    except Unauthorized:
        raise
    except BackendError:
        return None, None
    return bool(gid), names.get(gid) if gid else None


async def _employed(api: HrcApi, token: str, on: str) -> list[dict] | None:
    """当天在职的员工。离职时后端不会收尾分配记录，不按在职筛会把离职的人数进去；名单读不到时返回 None，由调用方如实说。"""
    try:
        return [e for e in await api.all_employees(token) if employed_on(e, on)]
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError):
        return None


def _headcount(staff: list[dict], winners: list[dict], dept_ids: set[str] | None) -> dict:
    """在职 / 有分配 / 没有分配。部门按员工现在挂的部门算，挂几个部门时有一个在范围里就算，与后端按部门筛分配的口径一致。"""
    scope = {e["id"] for e in staff if dept_ids is None or any(d.get("departmentId") in dept_ids for d in e.get("departments") or [])}
    assigned = len({a.get("employeeId") for a in winners} & scope)
    return {"employed": len(scope), "assigned": assigned, "unassigned": len(scope) - assigned}


def _default_text(default_set: bool | None, default: str | None, unassigned: int | None) -> str:
    if default:
        if unassigned is None:
            return f"没有任何分配记录的人落到默认考勤组「{default}」，不在这里计数。"
        return f"没有分配的 {unassigned} 人落到默认考勤组「{default}」。" if unassigned else ""
    if default_set is False:
        # 照模块设置页对「默认考勤组」选【不指定】的说明
        who = "既没有手工分配、也没落进任何分配规则的在职员工" if unassigned is None else f"没有分配的 {unassigned} 人" if unassigned else ""
        return f"默认考勤组是【不指定】：{who}当天没有排班、不核算，周期巡检会把这些人列为配置异常。" if who else ""
    return ""


def _basis(on: str, groups: list[dict], manual: list[dict], covered: int, inactive: int | None, default_text: str,
           dept_path: str | None, headcount_missing: bool) -> str:
    lines = [f"{g['group']}：{g['people']} 人（{'、'.join(f'{s} {n}' for s, n in g['bySource'].items())}）" for g in groups]
    if manual:
        shown = manual[:MANUAL_SHOWN]
        lines.append("手工分配（按失效日期从早到晚，不失效的排最后）：" + "；".join(_manual_line(m) for m in shown)
                     + (f" 等共 {len(manual)} 人" if len(manual) > len(shown) else ""))
    if covered:
        lines.append(f"另有 {covered} 条分配被同一个人更靠前的一层压住，不计入人数。")
    if inactive:
        lines.append(f"另有 {inactive} 条分配属于当天不在职的员工（离职时分配不会自动结束），不计入。")
    scope = (f"部门「{dept_path}」按每个人现在所在的部门算（含下级部门，挂几个部门的有一个在范围里就算），不是 {on} 当时所在的部门。"
             if dept_path else "")
    staff = ("，只数当天在职的人" if inactive is not None
             else "；员工名单没读到，人数里可能含当天已离职的人" + ("，也数不出那天在职多少人、多少人没有分配" if headcount_missing else ""))
    return ("\n".join(f"  - {l}" for l in lines) + "\n" if lines else "") + scope + (
        f"按 {on} 生效的分配记录计{staff}；同一个人有几层分配时按 {CHAIN} 只认最靠前的一层。" + default_text)


def _conclusion(on: str, name: str | None, people: int, groups: int, manual: int, default: str | None, headcount: dict | None) -> str:
    manual_text = f"，其中手工分配 {manual} 人" if manual else ""
    if headcount is not None:
        h = headcount
        return (f"{on} 那天在职 {h['employed']} 人，有分配 {h['assigned']} 人，没有分配 {h['unassigned']} 人"
                + (f"；有分配的人在 {groups} 个组{manual_text}" if people else "；那天没有任何生效的分配") + "。")
    if name is None:
        return f"{on} 共 {people} 人在 {groups} 个组{manual_text}。" if people else f"{on} 没有任何生效的分配。"
    if name == default:
        # 默认组的人大多没有分配记录，按记录数会把它说成空组
        counted = f"有分配记录的 {people} 人{manual_text}；" if people else "没有分配记录指向它；"
        return f"{on}「{name}」是默认考勤组：{counted}没有任何分配记录的人也都落在这里，这份盘点数不出这些人。"
    return f"{on}「{name}」共 {people} 人{manual_text}。" if people else f"{on}「{name}」里没有人。"


def _forbidden(noun: str) -> ToolOutcome:
    return ToolOutcome(f"没有查看{noun}的权限，请找管理员开通。", {"what": "assignments", "outcome": "forbidden"}, is_error=True)


async def read(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    query = (arguments.get("query") or "").strip()
    dept_query = (arguments.get("department") or "").strip()
    on = (arguments.get("date") or "").strip()
    if on and not is_date(on):
        return ToolOutcome(f"date 要写成 YYYY-MM-DD，收到的是「{on}」。", {"what": "assignments", "outcome": "bad_input"}, is_error=True)
    on = on or common.today()
    # 考勤组、部门是另外的权限，统一按「员工分配」报会让 HR 找错权限
    try:
        group = await resolve.group(api, token, query) if query else None
        names = {g["id"]: g.get("name") for g in await api.list_groups(token)}
    except Forbidden:
        return _forbidden("考勤组")
    dept, dept_ids = None, None
    if dept_query:
        try:
            dept = await resolve.department(api, token, dept_query)
            dept_ids = resolve.subtree(await api.list_all_departments(token), dept["id"])
        except Forbidden:
            return _forbidden("部门")
    default_set, default = await _default_group(api, token, names)
    # 不按考勤组让后端筛：一个人在这个组有分配，不等于此人最终在这个组，要拿到此人所有层才判得出。
    # 组已删除的分配后端排班时也不认，这里一样先剔掉再判定
    rows = [a for a in await api.list_assignments_on(token, on, department_id=dept["id"] if dept else None) if a.get("attendanceGroupId") in names]
    staff = await _employed(api, token, on)
    employed = None if staff is None else {e["id"] for e in staff}
    gone = [] if employed is None else [a for a in rows if a.get("employeeId") not in employed]
    winners, covered = _split([a for a in rows if employed is None or a.get("employeeId") in employed])
    if group:
        winners = [a for a in winners if a["attendanceGroupId"] == group["id"]]
        covered = [a for a in covered if a["attendanceGroupId"] == group["id"]]
        gone = [a for a in gone if a["attendanceGroupId"] == group["id"]]
    inactive = None if employed is None else len(gone)
    # 没有分配的人不属于任何组，点名一个组时只给这个组的人数
    headcount = _headcount(staff, winners, dept_ids) if staff is not None and group is None else None
    groups = _group_rows(winners, names)
    manual = _manual(winners, names)
    name = group.get("name") if group else None
    dept_path = dept["path"] if dept else None
    echo = f"分配盘点，{on}" + (f"，部门「{dept_path}」" if dept_path else "") + (f"，考勤组「{name}」" if name else "")
    outcome = "ok" if winners else "uncounted_default" if name is not None and name == default else "none"
    nxt = "某个人为什么在这个组：what=employee（query 给姓名或账号）；要改分配：hrc_preview_change（assignment_batch 手工指定）。"
    default_text = _default_text(default_set, default, headcount["unassigned"] if headcount else None)
    basis = _basis(on, groups, manual, len(covered), inactive, default_text, dept_path, staff is None and group is None)
    return ToolOutcome(four_parts(echo, _conclusion(on, name, len(winners), len(groups), len(manual), default, headcount), basis, nxt),
                       {"what": "assignments", "outcome": outcome, "date": on, "group": name, "department": dept_path, "people": len(winners),
                        "headcount": headcount, "groups": groups, "manualAssignments": manual, "coveredCount": len(covered),
                        "inactiveCount": inactive, "defaultGroup": default})
