from datetime import date as Date

import httpx

from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..changes import resolve
from ..changes.resolve import ResolveError
from ..employment import employed_on
from ..labels import label
from ..periods import parse_periods
from ..text import four_parts
from . import ToolOutcome, ToolSpec
from .evidence_common import who
from .find_employee import _account

DESCRIPTION = (
    "某一天某个考勤组或某个部门（含下级）计划谁上什么班：排班上班的人按班次分组列「姓名（账号）」，"
    "其中当天有已通过请假、出差、外出的人另列一组；休息日、法定节假日、公司假日各自分组；按部门看时，那天在职却没有排班的人单列。"
    "计划排班不等于实际到岗；另给这些人里当天有打卡的人（取自已核算的结果），要把某天改成休息、考虑给当天来打卡的人登记例外排班时用。"
    "HR 问「10 月 3 日生产交付部谁排了班」「这个组那天排的什么班」时用它，group 与 department 二选一，给系统里的考勤组名或部门名；"
    "两个都不给时按考勤组汇总全公司这一天：每组排班上班、不上班各几人，当天有打卡几人（其中排班不上班的几人）与名单，要看某组明细再带 group 查。"
    "全公司汇总与按部门看时，另列当天没排上班却打了卡的人（没有排班，或排的是休息 / 节假日），带部门与打卡时刻，"
    "以及当天班次与打卡不符的人（排的是上班，但实际打卡对不上排的班，多半是轮班没登记），供和部门长核对排班；"
    "要发出去核对就用 hrc_export 导出「排班异常」（按周期）。"
    "HR 说「一线」「车间」这类口头叫法时，先和 HR 确认对应哪个考勤组或部门再查。"
    "不要用它看谁缺卡、某天为什么这么判（用 hrc_list_period_issues 或 hrc_explain_day），不要用它看一段日子的排班表；"
    "某一个人某天的班用 hrc_explain_day，一个人一个月的排班用 hrc_get_employee_period（带 table=true 看整月月历）。"
)

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "date": {"type": "string", "description": "日期 YYYY-MM-DD"},
        "group": {"type": "string", "description": "考勤组名；与 department 二选一，两个都不给即全公司按考勤组汇总"},
        "department": {"type": "string", "description": "部门名或路径，含下级部门；与 group 二选一，两个都不给即全公司按考勤组汇总"},
    },
    "required": ["date"],
}

_PERSON = {"type": "object", "properties": {"name": {"type": ["string", "null"], "description": "姓名，取不到为 null"},
                                           "account": {"type": ["string", "null"], "description": "企微账号，没有时为 null"}}}
_GROUP_ROWS = {"type": "array", "items": {"type": "object", "properties": {
    "count": {"type": "integer"},
    "people": {"type": "array", "items": _PERSON, "description": "这组的人，按账号排，没有账号的按姓名排在后面；员工名单没取到时为空，只看 count"}}}}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "date": {"type": "string"},
    "scope": {"type": "object", "description": "{group: 考勤组名}、{department: 部门路径}，或全公司汇总时 {all: true}"},
    "groups": {"type": ["array", "null"], "items": {"type": "object"},
               "description": "只在全公司汇总时有：每组 group、working（排班上班人数）、nonWorking（日类型 → 人数）、punched（count、people 每人 name 与 account、onNonWorking，这天还没核算为 null）"},
    "working": {**_GROUP_ROWS, "description": "排班上班的人按班次分组，每组带 shift"},
    "onRequest": {**_GROUP_ROWS, "description": "排班上班的人里当天有已通过请假、出差、外出的，按单据类型分组，每组带 kinds"},
    "pendingRequestCount": {"type": "integer", "description": "排班上班的人里当天只有审批中单据的人数（还未计入核算）"},
    "nonWorking": {**_GROUP_ROWS, "description": "不上班的人按日类型分组，每组带 kind"},
    "unscheduled": {"type": "array", "items": _PERSON, "description": "那天在职却没有排班的人，每人 name 与 account；只在按部门看时有"},
    "punched": {"type": ["object", "null"], "description": "这些已排班的人里当天有打卡的（取自已核算的结果）：count、people（每人 name 与 account）、onNonWorking（其中排班不上班的人数，如休息日来打卡）；这天还没核算或没取到时为 null"},
    "offSchedulePunched": {"type": ["object", "null"], "description": "全公司汇总或按部门看时有：当天没排上班却打了卡的人（没有排班行，或排的是休息 / 节假日）——"
                                                                 "count 总人数、pendingCount 待处理人数、reviewedCount 已核对人数、"
                                                                 "people（每人 name、account、department、schedule 当天排班、group、punches 打卡时刻（休息日上夜班，零点后的卡也算这天，写成「次日 HH:MM」）、"
                                                                 "review：待处理为 null，已核对为 {reason 加班 / 偶然打卡 / 其他, note, reviewer, reviewedAt}）；没取到为 null"},
    "shiftMismatch": {"type": ["object", "null"], "description": "全公司汇总或按部门看时有：当天班次与打卡不符的人（排的是上班，实际打卡对不上排的班）——"
                                                            "count、people（每人 name、account、department）；没取到为 null"},
    "incomplete": {"type": "array", "items": {"type": "string"}, "description": "没取到的部分，如班次名称、人员账号、请假出差外出单"}}}

# 每批人数只为控制查询串长度，不是业务口径
_ROSTER_BATCH = 100
# 一组人数超过它，人话里就不逐个列人（结构化字段仍给全），免得整屏刷名单
_LIST_CAP = 30
_WORKDAY = "工作日"
_REST = "休息日"
_NON_WORKING_ORDER = (_REST, "法定节假日", "公司假日")
_REQUEST_KINDS = (("请假", "leave"), ("出差", "business-trip"), ("外出", "outing"))
_APPROVED = "已通过"
_PENDING = "审批中"
_UNNAMED_SHIFT = "班次（名称没取到）"
_NO_SHIFT = "未指定班次"
_NAMES_MISSING = "班次名称"
_ACCOUNTS_MISSING = "人员账号"


def _reason(err: BaseException) -> str:
    if isinstance(err, Forbidden):
        return "没有查看权限"
    if isinstance(err, BackendError):
        return err.message
    return "暂时连不上后端"


def _person(emp: dict) -> dict:
    return {"name": emp.get("name") or None, "account": _account(emp)}


def _listed(ids, people: dict[str, dict] | None) -> list[dict]:
    """按账号排，没有账号的按姓名排在后面；名单里对不上的人只计数，不把内部 Id 给出去。"""
    found = [people[i] for i in ids if i in people] if people is not None else []
    return sorted(found, key=lambda p: (p["account"] is None, p["account"] or p["name"] or ""))


def _group_rows(rows: list[dict], key, people: dict[str, dict] | None, name: str) -> list[dict]:
    buckets: dict[str, list[str]] = {}
    for r in rows:
        buckets.setdefault(key(r), []).append(r["employeeId"])
    out = []
    for k, ids in buckets.items():
        out.append({name: k, "count": len(ids), "people": _listed(ids, people)})
    return out


def _day_kind(r: dict) -> str:
    return str(label("day_kind", r.get("kind")))


async def _requests_on(api: HrcApi, token: str, day: str) -> tuple[dict[str, list[str]], set[str], list[str]]:
    """当天各类单据：已通过的人 → 类型列表，只有审批中的人，没取到的类型。"""
    approved: dict[str, list[str]] = {}
    pending: set[str] = set()
    failed: list[str] = []
    for kind, endpoint in _REQUEST_KINDS:
        try:
            items = await api.list_requests(token, endpoint, None, day, day)
        except Unauthorized:
            raise
        except (BackendError, httpx.HTTPError):
            failed.append(kind)
            continue
        for r in items:
            if not (str(r.get("dateFrom") or "")[:10] <= day <= str(r.get("dateTo") or r.get("dateFrom") or "")[:10]):
                continue
            status = label("request_status", r.get("status"))
            if status == _APPROVED:
                kinds = approved.setdefault(r.get("employeeId"), [])
                if kind not in kinds:
                    kinds.append(kind)
            elif status == _PENDING:
                pending.add(r.get("employeeId"))
    return approved, pending - set(approved), failed


_TOO_MANY = "人数较多，这里不逐个列人；要完整名单直接说，名单都在结果里"
_TOO_MANY_DEPT = "，或换一个更小的下级部门"


def _people(g: dict, hint: str) -> str:
    if not g["count"]:
        return "0 人"
    if g["count"] > _LIST_CAP:
        return f"{g['count']} 人（{hint}）"
    shown = "、".join(who(p["name"], p["account"]) for p in g["people"])
    hidden = g["count"] - len(g["people"])
    if not shown:
        return f"{g['count']} 人（姓名与账号没取到）"
    return f"{g['count']} 人：{shown}" + (f"，另 {hidden} 人姓名与账号没取到" if hidden else "")


async def _punched_on(api: HrcApi, token: str, day: str, ids: list[str]) -> set[str] | None:
    """这些人里当天有打卡的；取自已核算的逐日结果，这天还没核算（没有周期或没有结果）时为 None。"""
    period = next((p for p in parse_periods(await api.list_periods(token)) if p.date_from.isoformat() <= day <= p.date_to.isoformat()), None)
    if period is None:
        return None
    rows: list[dict] = []
    for i in range(0, len(ids), _ROSTER_BATCH):
        rows.extend(await api.day_facts(token, period.code, employee_ids=ids[i:i + _ROSTER_BATCH]))
    rows = [r for r in rows if str(r.get("date") or "")[:10] == day]
    if not rows:
        return None
    return {r["employeeId"] for r in rows if (r.get("punchCount") or 0) > 0}


async def _schedules_by_group(api: HrcApi, token: str, day: str, groups: list[dict] | None = None) -> list[tuple[dict, list[dict]]]:
    """这几个考勤组（不给时为每个启用的考勤组）这一天的排班行。"""
    if groups is None:
        groups = [g for g in await api.list_groups(token) if g.get("isActive") is not False]
    return [(g, [r for r in await api.group_schedules(token, g["id"], day, day) if str(r.get("date") or "")[:10] == day]) for g in groups]


# 员工 / 考勤组排班覆盖定的天就是例外排班：改节假日日历或考勤组作息都不动它
_PINNED = {label("schedule_decided_by", 0), label("schedule_decided_by", 1)}


def _pinned(row: dict) -> bool:
    return row.get("decidedBy") is not None and label("schedule_decided_by", row["decidedBy"]) in _PINNED


async def _group_punches(api: HrcApi, token: str, day: str, groups: list[dict] | None = None) -> tuple[list[tuple[dict, list[dict]]], set[str]] | None:
    """各组这一天的排班行与其中当天有打卡的人；这天没有排班或还没核算时为 None。"""
    per_group = await _schedules_by_group(api, token, day, groups)
    scheduled = sorted({r["employeeId"] for _, rows in per_group for r in rows})
    punched = await _punched_on(api, token, day, scheduled) if scheduled else None
    return None if punched is None else (per_group, punched)


def _by_group(per_group: list[tuple[dict, list[dict]]], ids: set[str]) -> list[dict]:
    """只列有人的组，人多的在前。"""
    rows = [{"group": g.get("name") or g.get("code"), "count": len({r["employeeId"] for r in rows} & ids)} for g, rows in per_group]
    return sorted((x for x in rows if x["count"]), key=lambda x: (-x["count"], x["group"]))


async def punched_by_group(api: HrcApi, token: str, day: str) -> dict | None:
    """全公司这一天按考勤组的打卡人数 {count, byGroup: [{group, count}], pinned}，给改节假日日历用：
    当天已是例外排班的人日历改不动，只计入 pinned，不进 count 与 byGroup。
    这天没有排班或还没核算时为 None，后端出错照常抛出。"""
    got = await _group_punches(api, token, day)
    if got is None:
        return None
    per_group, punched = got
    pinned = {r["employeeId"] for _, rows in per_group for r in rows if _pinned(r)} & punched
    hit = punched - pinned
    return {"count": len(hit), "byGroup": _by_group(per_group, hit), "pinned": len(pinned)}


async def punched_among(api: HrcApi, token: str, day: str, employee_ids: list[str]) -> set[str] | None:
    """这些人里当天有打卡的；这天还没核算时为 None，后端出错照常抛出。"""
    return await _punched_on(api, token, day, sorted(employee_ids))


async def punched_in_groups(api: HrcApi, token: str, day: str, groups: list[dict], among: set[str]) -> tuple[dict, set[str]] | None:
    """这几个考勤组这一天、among 这些人里有打卡的：({count, byGroup: [{group, count}]}, 这些人的 id)；这天没有排班或还没核算时为 None。"""
    got = await _group_punches(api, token, day, groups)
    if got is None:
        return None
    per_group, punched = got
    hit = punched & among
    return {"count": len(hit), "byGroup": _by_group(per_group, hit)}, hit


async def roster_days(api: HrcApi, token: str, employee_ids: list[str], from_: str, to: str) -> list[dict]:
    """一批人在区间内的排班行，分批取以控制查询串长度。"""
    days: list[dict] = []
    for i in range(0, len(employee_ids), _ROSTER_BATCH):
        days.extend((await api.roster(token, employee_ids[i:i + _ROSTER_BATCH], from_, to) or {}).get("days") or [])
    return days


_NO_SCHEDULE = "没有排班"


async def _off_schedule(api: HrcApi, token: str, day: str, department_id: str | None) -> tuple[dict | None, str | None]:
    """当天没排上班却打了卡的人（没有排班行，或排的是休息 / 节假日）。返回 (结果, 没取到的原因)。"""
    try:
        rows = await api.unscheduled_punches(token, [day], department_id)
    except Unauthorized:
        raise
    except Forbidden:
        return None, "没有查看打卡记录的权限"
    except (BackendError, httpx.HTTPError) as err:
        return None, _reason(err)
    people = [{"name": r.get("employeeName"), "account": r.get("weComAccount"), "department": r.get("departments"),
               "schedule": _NO_SCHEDULE if r.get("scheduleKind") is None else label("day_kind", r["scheduleKind"]),
               "group": r.get("attendanceGroupName"),
               "punches": [_punch_clock(day, str(t)) for t in r.get("punchTimesLocal") or []],
               "review": _review(r.get("review"))} for r in rows]
    reviewed = sum(1 for p in people if p["review"])
    return {"count": len(people), "pendingCount": len(people) - reviewed, "reviewedCount": reviewed, "people": people}, None


def _punch_clock(day: str, local: str) -> str:
    """归这天、落在次日的卡写「次日 HH:MM」，免得夜里零点后的卡读成当天凌晨。"""
    return ("次日 " if local[:10] > day else "") + local[11:16]


def _review(raw: dict | None) -> dict | None:
    """后端 review 为 null 即待处理；已核对的把原因译成中文。"""
    if not raw:
        return None
    return {"reason": label("off_schedule_review_reason", raw.get("reason")), "note": raw.get("note"),
            "reviewer": raw.get("reviewerName"), "reviewedAt": raw.get("reviewedAt")}


def _review_split(found: dict) -> str:
    return f"待处理 {found['pendingCount']} 人、已核对 {found['reviewedCount']} 人"


async def _shift_mismatch(api: HrcApi, token: str, day: str, department_id: str | None) -> tuple[dict | None, str | None]:
    """当天班次与打卡不符的人（排的是上班，被挑作上班卡的是自己的下班卡或反过来）。返回 (结果, 没取到的原因)。"""
    try:
        body = await api.list_issues(token, from_=day, to=day, department_id=department_id, issue_types=["ShiftMismatch"])
    except Unauthorized:
        raise
    except Forbidden:
        return None, "没有查看异常的权限"
    except (BackendError, httpx.HTTPError) as err:
        return None, _reason(err)
    people = [{"name": r.get("employeeName"), "account": r.get("weComAccount"), "department": r.get("departmentName")}
              for r in body.get("items") or []]
    # 一页至多取 200 条，人数取后端的总数
    return {"count": body.get("totalCount", len(people)), "people": people}, None


def _shift_mismatch_lines(found: dict | None, error: str | None) -> list[str]:
    if found is None:
        return [f"  - 当天班次与打卡不符：没取到（{error}）"]
    if not found["count"]:
        return ["  - 当天班次与打卡不符：0 人"]
    if found["count"] > _LIST_CAP:
        return [f"  - 当天班次与打卡不符 {found['count']} 人（人数较多，这里不逐个列人；名单在结果里，也可以用 hrc_export 导出「排班异常」）"]
    head = f"  - 当天班次与打卡不符 {found['count']} 人（排的班与实际打卡对不上，多半是轮班没登记，要改排班或确认）："
    return [head] + [f"    - {who(p['name'], p['account'])} · {p['department'] or '无部门'}" for p in found["people"]]


def _off_schedule_lines(found: dict | None, error: str | None) -> list[str]:
    if found is None:
        return [f"  - 当天没排上班但有打卡：没取到（{error}）"]
    if not found["count"]:
        return ["  - 当天没排上班但有打卡：0 人"]
    if found["count"] > _LIST_CAP:
        return [f"  - 当天没排上班但有打卡 {found['count']} 人，{_review_split(found)}（人数较多，这里不逐个列人；名单在结果里，也可以用 hrc_export 导出「排班异常」发给部门长核对）"]
    head = f"  - 当天没排上班但有打卡 {found['count']} 人，{_review_split(found)}（待处理的要和部门长核对排班是不是没更新）："
    return [head] + [f"    - {who(p['name'], p['account'])} · {p['department'] or '无部门'} · {p['schedule']}"
                     + (f"（{p['group']}）" if p["group"] else "") + f" · 打卡 {'、'.join(p['punches'])}"
                     + (f" · 已核对 · {p['review']['reason']}" if p["review"] else "") for p in found["people"]]


async def _all_groups(api: HrcApi, token: str, day: str) -> ToolOutcome:
    """全公司这一天按考勤组汇总：一次调用代替逐组查，打卡取自已核算的结果。"""
    echo = f"{day} 全公司按考勤组的计划排班与当天打卡"
    try:
        per_group = await _schedules_by_group(api, token, day)
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError) as err:
        return ToolOutcome(f"排班没取到：{_reason(err)}，稍后再问一次。", {"date": day, "scope": {"all": True}}, is_error=True)
    incomplete: list[str] = []
    people = None
    try:
        people = {e["id"]: _person(e) for e in await api.all_employees(token)}
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError):
        incomplete.append(_ACCOUNTS_MISSING)
    scheduled = sorted({r["employeeId"] for _, rows in per_group for r in rows})
    punched_ids: set[str] | None = None
    if scheduled:
        try:
            punched_ids = await _punched_on(api, token, day, scheduled)
        except Unauthorized:
            raise
        except (BackendError, httpx.HTTPError):
            incomplete.append("当天打卡")
    out = []
    for g, rows in per_group:
        if not rows:
            continue
        rest = [r for r in rows if _day_kind(r) != _WORKDAY]
        ids = {r["employeeId"] for r in rows}
        hit = None if punched_ids is None else ids & punched_ids
        out.append({"group": g.get("name") or g.get("code"), "working": len(rows) - len(rest),
                    "nonWorking": {k: sum(1 for r in rest if _day_kind(r) == k) for k in dict.fromkeys(_day_kind(r) for r in rest)},
                    "punched": None if hit is None else {"count": len(hit), "people": _listed(hit, people),
                                                         "onNonWorking": sum(1 for r in rest if r["employeeId"] in hit)}})
    out.sort(key=lambda x: (-x["working"], x["group"]))
    if not out:
        return ToolOutcome(four_parts(echo, "这天没有任何排班行。", "按各考勤组那天的排班行汇总。", "日期对吗？要看某组用 group 查。"),
                           {"date": day, "scope": {"all": True}, "groups": [], "incomplete": incomplete})
    def punched_text(x):
        p = x["punched"]
        if p is None:
            return "看不到（这天还没核算）" if "当天打卡" not in incomplete else "没取到"
        return f"{p['count']} 人" + (f"（其中排班不上班 {p['onNonWorking']} 人）" if p["onNonWorking"] else "")
    table = ["| 考勤组 | 排班上班 | 不上班 | 当天有打卡 |", "|---|---|---|---|"]
    table += [f"| {x['group']} | {x['working']} | {'、'.join(f'{k} {n}' for k, n in x['nonWorking'].items()) or '0'} | {punched_text(x)} |" for x in out]
    hint = _TOO_MANY
    details = [f"  - {x['group']} 当天有打卡 {_people(x['punched'], hint)}" for x in out if x["punched"] and x["punched"]["count"]]
    total_working = sum(x["working"] for x in out)
    off, off_error = await _off_schedule(api, token, day, None)
    mismatch, mismatch_error = await _shift_mismatch(api, token, day, None)
    conclusion = (f"{len(out)} 个考勤组这天有排班，排班上班共 {total_working} 人。"
                  + (f"没排上班却打了卡的 {off['count']} 人（{_review_split(off)}）。" if off else "")
                  + (f"班次与打卡不符的 {mismatch['count']} 人。" if mismatch and mismatch["count"] else "")
                  + ("员工名单没取到，只给人数、不列人。" if _ACCOUNTS_MISSING in incomplete else ""))
    basis = "\n".join(["按各考勤组那天的排班行汇总；打卡取自已核算的结果，计划排班不等于实际到岗。", *table, *details, *_off_schedule_lines(off, off_error),
                       *_shift_mismatch_lines(mismatch, mismatch_error)])
    return ToolOutcome(four_parts(echo, conclusion, basis, "要看某组的班次与名单，带 group 再查；要把这天改成休息，先问 HR 当天有打卡的人要不要登记例外排班；"
                                  "排班有问题的人要发给部门长核对，用 hrc_export 导出「排班异常」（带 period）。"),
                       {"date": day, "scope": {"all": True}, "groups": out, "offSchedulePunched": off, "shiftMismatch": mismatch, "incomplete": incomplete})


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    day = str(arguments.get("date", "")).strip()
    group_name = str(arguments.get("group") or "").strip()
    dept_name = str(arguments.get("department") or "").strip()
    if group_name and dept_name:
        return ToolOutcome("要说清看哪一拨人：group（考勤组名）和 department（部门名或路径）二选一，只给一个；都不给是全公司按考勤组汇总。", {"date": day}, is_error=True)
    try:
        day = Date.fromisoformat(day).isoformat()
    except ValueError:
        return ToolOutcome(f"日期「{day}」看不懂，请用 YYYY-MM-DD，如 2026-10-03。", {"date": day}, is_error=True)

    if not group_name and not dept_name:
        return await _all_groups(api, token, day)
    try:
        if group_name:
            g = await resolve.group(api, token, group_name)
            scope = {"group": g.get("name") or g.get("code") or group_name}
            echo = f"{day} 考勤组「{scope['group']}」的计划排班"
        else:
            d = await resolve.department(api, token, dept_name)
            scope = {"department": d["path"]}
            echo = f"{day} 部门「{d['path']}」（含下级）的计划排班"
    except Unauthorized:
        raise
    except ResolveError as err:
        return ToolOutcome(str(err), {"date": day}, is_error=True)
    except Forbidden:
        text = "没有查看考勤组的权限，请找管理员开通。" if group_name else "没有查看部门的权限，请找管理员开通。"
        return ToolOutcome(text, {"date": day}, is_error=True)
    except (BackendError, httpx.HTTPError) as err:
        return ToolOutcome(f"名字没能对上：{_reason(err)}，稍后再试。", {"date": day}, is_error=True)

    incomplete: list[str] = []
    try:
        employees = await api.all_employees(token)
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError) as err:
        if dept_name:
            return ToolOutcome(f"员工名单没取到：{_reason(err)}，按部门看排班需要它。", {"date": day, "scope": scope}, is_error=True)
        employees = None
        incomplete.append(_ACCOUNTS_MISSING)

    unscheduled: list[dict] | None = None
    try:
        if group_name:
            rows = await api.group_schedules(token, g["id"], day, day)
        else:
            depts = await api.list_all_departments(token)
            ids = resolve.subtree(depts, d["id"])
            members = [e for e in employees if employed_on(e, day) and any(x.get("departmentId") in ids for x in e.get("departments") or [])]
            member_ids = [e["id"] for e in members]
            rows = []
            for i in range(0, len(member_ids), _ROSTER_BATCH):
                body = await api.roster(token, member_ids[i:i + _ROSTER_BATCH], day, day)
                rows.extend(body.get("days") or [])
            wanted = set(member_ids)
            rows = [r for r in rows if r.get("employeeId") in wanted]
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError) as err:
        return ToolOutcome(f"排班没取到：{_reason(err)}，稍后再问一次。", {"date": day, "scope": scope}, is_error=True)
    rows = [r for r in rows if str(r.get("date") or "")[:10] == day]
    if dept_name:
        scheduled = {r["employeeId"] for r in rows}
        unscheduled = _listed([e["id"] for e in members if e["id"] not in scheduled], {e["id"]: _person(e) for e in members})

    shift_names: dict[str, str] = {}
    try:
        shift_names = {s["id"]: s.get("name") or s.get("code") or _UNNAMED_SHIFT for s in await api.list_shifts(token)}
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError):
        pass

    def shift_of(r: dict) -> str:
        if not r.get("shiftId"):
            return _NO_SHIFT
        return shift_names.get(r["shiftId"], _UNNAMED_SHIFT)

    people = {e["id"]: _person(e) for e in employees} if employees is not None else None
    work_rows = [r for r in rows if _day_kind(r) == _WORKDAY]
    rest_rows = [r for r in rows if _day_kind(r) != _WORKDAY]
    working = sorted(_group_rows(work_rows, shift_of, people, "shift"), key=lambda w: (-w["count"], w["shift"]))
    if any(w["shift"] == _UNNAMED_SHIFT for w in working):
        incomplete.insert(0, _NAMES_MISSING)
    order = {k: i for i, k in enumerate(_NON_WORKING_ORDER)}
    non_working = sorted(_group_rows(rest_rows, _day_kind, people, "kind"), key=lambda n: (order.get(n["kind"], len(order)), n["kind"]))

    approved: dict[str, list[str]] = {}
    pending: set[str] = set()
    failed_kinds: list[str] = []
    if work_rows:
        approved, pending, failed_kinds = await _requests_on(api, token, day)
    working_ids = {r["employeeId"] for r in work_rows}
    on_request_rows = [r for r in work_rows if r["employeeId"] in approved]
    on_request = sorted(_group_rows(on_request_rows, lambda r: "、".join(approved[r["employeeId"]]), people, "kinds"),
                        key=lambda g: (-g["count"], g["kinds"]))
    pending_count = len(pending & working_ids)
    if failed_kinds:
        incomplete.append(f"{'、'.join(failed_kinds)}单")
    checked = len(failed_kinds) < len(_REQUEST_KINDS)

    punched_ids: set[str] | None = None
    if rows:
        try:
            punched_ids = await _punched_on(api, token, day, sorted({r["employeeId"] for r in rows}))
        except Unauthorized:
            raise
        except (BackendError, httpx.HTTPError):
            incomplete.append("当天打卡")
    punched = None if punched_ids is None else {
        "count": len(punched_ids), "people": _listed(punched_ids, people),
        "onNonWorking": sum(1 for r in rest_rows if r["employeeId"] in punched_ids)}

    off, off_error = (await _off_schedule(api, token, day, d["id"])) if dept_name else (None, None)
    mismatch, mismatch_error = (await _shift_mismatch(api, token, day, d["id"])) if dept_name else (None, None)
    structured = {"date": day, "scope": scope, "working": working, "nonWorking": non_working, "punched": punched, "incomplete": incomplete}
    if dept_name:
        structured["offSchedulePunched"] = off
        structured["shiftMismatch"] = mismatch
    if work_rows and checked:
        structured["onRequest"] = on_request
        structured["pendingRequestCount"] = pending_count
    if unscheduled is not None:
        structured["unscheduled"] = unscheduled

    counts = {n["kind"]: n["count"] for n in non_working}
    head = f"排班上班 {len(work_rows)} 人" + (f"（{'、'.join(f'{w['shift']} {w['count']} 人' for w in working)}）" if working else "")
    if work_rows and checked:
        head += f"，其中当天有已通过请假 / 出差 / 外出 {len(on_request_rows)} 人" + (f"（审批中另有 {pending_count} 人）" if pending_count else "")
    parts = [head, f"休息 {counts.get(_REST, 0)} 人"]
    parts += [f"{k} {c} 人" for k, c in counts.items() if k != _REST]
    if unscheduled:
        parts.append(f"没有排班 {len(unscheduled)} 人")
    if punched is not None:
        parts.append(f"当天有打卡 {punched['count']} 人" + (f"（其中排班不上班的 {punched['onNonWorking']} 人）" if punched["onNonWorking"] else ""))
    conclusion = "，".join(parts) + "。"
    if not rows and not unscheduled:
        conclusion = "这天没有任何排班行。" if group_name else "这天部门里没有在职的人，也就没有排班。"
    if work_rows and failed_kinds:
        missed = "、".join(failed_kinds)
        conclusion += f"{missed}单没取到，排班上班人数没有扣除当天{missed}的人。"
    if _NAMES_MISSING in incomplete:
        conclusion += f"有班次名称没取到，按「{_UNNAMED_SHIFT}」列。"
    if _ACCOUNTS_MISSING in incomplete:
        conclusion += "员工名单没取到，只给人数、不列人。"
    if work_rows:
        conclusion += "这是计划排班，不等于当天实际到岗的人。"

    hint = _TOO_MANY + (_TOO_MANY_DEPT if dept_name else "")
    lines = [f"  - {w['shift']} {_people(w, hint)}" for w in working]
    lines += [f"  - 排班上班但当天有已通过{g['kinds']} {_people(g, hint)}" for g in on_request]
    lines += [f"  - {n['kind']} {_people(n, hint)}" for n in non_working]
    if unscheduled:
        lines.append(f"  - 没有排班 {len(unscheduled)} 人" + (f"（{hint}）" if len(unscheduled) > _LIST_CAP else f"：{'、'.join(who(p['name'], p['account']) for p in unscheduled)}"))
    if punched is not None:
        lines.append(f"  - 当天有打卡（取自已核算的结果，不分班次） {_people(punched, hint)}")
    elif rows and "当天打卡" not in incomplete:
        lines.append("  - 当天有没有打卡看不到：这天还没核算")
    if dept_name:
        lines += _off_schedule_lines(off, off_error) + _shift_mismatch_lines(mismatch, mismatch_error)
    basis = "\n".join(["按班次与日类型分组（计划排班；最后一行列出这些人里当天打了卡的）：", *lines] if lines else ["没有可列的人。"])
    if on_request:
        basis += "\n当天有已通过请假、出差、外出的人仍算在上面的班次人数里；审批中的单通过并重新导入前不计入核算。"
    if group_name:
        basis += "\n名单按那天这个考勤组的排班行算，只列已排班的人；该在组里却没排班的人请看 hrc_list_setup_issues。"
    else:
        basis += ("\n名单按那天在职（任职段覆盖这天）且当前所在部门在这个部门或其下级来算；"
                  "系统不留部门变动历史，那天之后调过部门的人按现在的部门归属，这与按考勤组看（按那天的排班行）不同。")

    steps = []
    if unscheduled:
        steps.append("没有排班的人用 hrc_list_setup_issues 看缺排班或没有分配")
    steps.append("问谁实际到了、谁缺卡用 hrc_list_period_issues 或 hrc_explain_day")
    steps.append("要临时调班用 hrc_preview_change")
    return ToolOutcome(four_parts(echo, conclusion, basis, "；".join(steps) + "。"), structured)


SPEC = ToolSpec(name="hrc_get_day_roster", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Schedules", handler=run)
