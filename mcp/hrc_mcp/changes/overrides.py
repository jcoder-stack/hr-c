import httpx

from ..backend import BackendError, Unauthorized
from ..config_text import hm
from ..download_store import DownloadEntry
from ..labels import label, parse_label
from ..tools import export
from ..tools.day_roster import punched_among, punched_in_groups, roster_days
from ..tools.evidence_common import who
from . import ChangeKind, PreviewResult, register, resolve
from .calendars import rest_day_punches
from .override_xlsx import MEDIA_TYPE, override_workbook
from .render import (
    attention_first,
    override_day_lines,
    override_rows,
    render_schedule_overrides,
)

_SCOPES = {"员工": 0, "考勤组": 1}
SHIFT_REQUIRED = "Attendance:010203"

# 技术常量：选项只供 HR 挑，列太长反而难读
SHIFT_OPTION_GROUPS = 10
SHIFT_OPTIONS_PER_GROUP = 10


def _pattern_shift_ids(group: dict) -> list[str]:
    """作息模式里工作日用的班次：周固定 / 大小周是 shiftId，循环 / 轮换是序列里的非空位（空位是休息）。"""
    wp = group.get("workPattern") or {}
    return list(dict.fromkeys(i for i in [wp.get("shiftId"), *(wp.get("sequence") or [])] if i))


def _shift_text(shift: dict) -> str:
    name = shift.get("name") or ""
    segs = [f"{hm(x.get('start'))}-{hm(x.get('end'))}" for x in shift.get("segments") or []]
    # 不少班次名本身就写了时间（如「白班 08:00-17:30」），再接一遍就重复了
    return f"{name} {'、'.join(segs)}" if segs and not all(x in name for x in segs) else name


def _current_shifts(unresolved: list[dict]) -> list[dict]:
    """改不了的那些天各人现在排的班次与人数；HR 想按原来的班，就是从这里挑。"""
    people: dict[str, set] = {}
    for r in unresolved:
        if r["fromShiftName"]:
            people.setdefault(r["fromShiftName"], set()).add(r["employeeId"])
    return [{"shift": name, "count": len(ids)} for name, ids in people.items()]


async def _involved_groups(api, token, scope_groups: list[dict] | None, unresolved: list[dict], date_from: str, date_to: str) -> list[dict]:
    """改不了的那些天各人所在的考勤组：组范围就是目标组；员工范围读这几人在区间内的排班行，取那几天行上的组。"""
    if scope_groups is not None:
        return scope_groups
    employee_ids = list(dict.fromkeys(r["employeeId"] for r in unresolved if r["employeeId"]))
    if not employee_ids:
        return []
    wanted = {(r["employeeId"], (r["date"] or "")[:10]) for r in unresolved}
    roster = await api.roster(token, employee_ids, date_from, date_to) or {}
    group_ids = dict.fromkeys(d["attendanceGroupId"] for d in roster.get("days") or []
                              if d.get("attendanceGroupId") and (d.get("employeeId"), (d.get("date") or "")[:10]) in wanted)
    if not group_ids:
        return []
    by_id = {g["id"]: g for g in await api.list_groups(token)}
    return [by_id[i] for i in group_ids if i in by_id]


async def _shift_options(api, token, scope_groups, unresolved, date_from, date_to) -> list[dict]:
    """涉及的考勤组在工作日用的班次，只列给 HR 挑，不替 HR 选；读不到就不列。"""
    try:
        groups = await _involved_groups(api, token, scope_groups, unresolved, date_from, date_to)
        shifts = {x["id"]: x for x in await api.list_shifts(token)} if groups else {}
    except BackendError:
        return []
    options = []
    for g in groups[:SHIFT_OPTION_GROUPS]:
        names = [_shift_text(shifts[i]) for i in _pattern_shift_ids(g) if i in shifts]
        if names:
            options.append({"group": g.get("name") or g.get("code") or "", "shifts": names[:SHIFT_OPTIONS_PER_GROUP]})
    return options


def _next_step(current: list[dict], options: list[dict]) -> str:
    parts = []
    if current:
        which = "这个班次" if len(current) == 1 else "对应的班次"
        parts.append("这些人当天现在排的是：" + "；".join(f"{c['shift']} {c['count']} 人" for c in current) + f"；HR 说按原来的班，就用{which}再预览。")
    if options:
        listed = "；".join(f"{o['group']}：" + "、".join(o["shifts"]) for o in options)
        split = "涉及几个考勤组时按组分开预览，各选各的班次。" if len(options) > 1 else ""
        parts.append(f"涉及的考勤组工作日用的班次：{listed}。请 HR 选一个班次再预览，工具不替 HR 选。{split}")
    elif not current:
        parts.append("请 HR 指定班次（可用 hrc_describe_config 查这个组的班次）再预览。")
    else:
        parts.append("其他班次请 HR 指定（可用 hrc_describe_config 查这个组的班次），工具不替 HR 选。")
    return "".join(parts)


_REST_BASIS = "考勤组作息是休息日，例外排班改成上班要指定班次，不沿用现在的排班（现在的排班可能来自节假日日历）。"


def _refusal(s: dict, rows: list[dict], options: list[dict], body: dict) -> PreviewResult:
    unresolved = [r for r in rows if r["unresolved"]]
    text = ("一天都改不了：改成上班没给班次。\n"
            f"{s['employees']} 人里 {s['unresolvedDays']} 天没给班次改不了" + (f"、{s['closedDays']} 天已封账不动" if s["closedDays"] else "") + "：\n"
            + "\n".join(override_day_lines(attention_first([r for r in rows if r["unresolved"] or r["closed"]]))))
    if all(r["fromKind"] is None for r in unresolved):
        basis = "这些天没有排班，考勤组作息也是休息日，例外排班改成上班要指定班次。"
    else:
        basis = "这些天" + _REST_BASIS
    s["currentShifts"] = _current_shifts(unresolved)
    return PreviewResult(text, s, {"body": body}, block_reason="refused", refuse_basis=basis, refuse_next=_next_step(s["currentShifts"], options))


async def _group_refusal(api, token, groups: list[dict], date_from: str, date_to: str, body: dict) -> PreviewResult:
    """组范围改上班没给班次时后端在预览前就拒绝，拿不到逐日明细；按同样的口径说清并列出这些组的班次。"""
    options = await _shift_options(api, token, groups, [], date_from, date_to)
    names = "、".join(f"「{g.get('name') or g.get('code')}」" for g in groups)
    days = f"{date_from} 按考勤组作息是休息日" if date_from == date_to else f"在 {date_from} 至 {date_to} 里有日子按考勤组作息是休息日"
    text = f"一天都改不了：改成上班没给班次。\n{names}{days}，没给班次就改不了。"
    s = {"shiftOptions": options, "currentShifts": []}
    return PreviewResult(text, s, {"body": body}, block_reason="refused", refuse_basis="这些天" + _REST_BASIS, refuse_next=_next_step([], options))


_REST = "休息"
_REST_KINDS = (_REST, "调休（算出勤）")


def _rest_punch_line(prefix: str, punched: dict) -> str:
    if not punched["count"]:
        return f"{prefix}当天这些人都没有打卡"
    if "byGroup" in punched:
        detail = "、".join(f"{g['group']} {g['count']} 人" for g in punched["byGroup"])
    else:
        detail = "、".join(who(x["name"], x["account"]) for x in punched["people"])
    return f"{prefix}当天这些人里有 {punched['count']} 人打了卡（{detail}）；登记休息后这些卡会变成休息日打卡，确认是 HR 要的再提交"


async def _rest_punches(api, token, rows: list[dict], groups: list[dict] | None) -> tuple[list[str], dict]:
    """登记休息的那几天，这次真正改成休息的人里当天谁打了卡：组范围按组计人数，员工范围列出姓名（账号）。
    同时在这些行上记下当天打没打卡（punched），取不到的天记 None。"""
    changed: dict[str, dict[str, dict]] = {}
    for r in rows:
        if r["changed"] and not r["closed"] and r["employeeId"]:
            changed.setdefault(r["date"][:10], {})[r["employeeId"]] = {"name": r["employeeName"] or None, "account": r["weComAccount"] or None}
    hits: dict[str, set[str]] = {}

    async def fetch(day: str) -> dict | None:
        people = changed[day]
        if groups is not None:
            got = await punched_in_groups(api, token, day, groups, set(people))
            if got is None:
                return None
            punched, hits[day] = got
            return punched
        hit = await punched_among(api, token, day, list(people))
        if hit is None:
            return None
        hits[day] = hit
        shown = sorted((people[i] for i in hit), key=lambda x: (x["account"] is None, x["account"] or x["name"] or ""))
        return {"count": len(hit), "people": shown}

    result = await rest_day_punches([(d, f"{d[5:10]} ") for d in sorted(changed)], fetch, _rest_punch_line)
    for r in rows:
        day = (r["date"] or "")[:10]
        if r["employeeId"] in changed.get(day, {}):
            r["punchChecked"] = True
            r["punched"] = r["employeeId"] in hits[day] if day in hits else None
    return result


async def _attach_groups(api, token, rows: list[dict], groups: list[dict] | None, date_from: str, date_to: str) -> None:
    """每行补上当天所在的考勤组：只有一个目标组时就是它；否则读这些人在区间内的排班行，读不到的留 None（没取到）。"""
    if groups is not None and len(groups) == 1:
        for r in rows:
            r["group"] = groups[0].get("name") or groups[0].get("code")
        return
    ids = sorted({r["employeeId"] for r in rows if r["employeeId"]})
    if not ids:
        return
    try:
        days = await roster_days(api, token, ids, date_from, date_to)
        group_of = {(d.get("employeeId"), (d.get("date") or "")[:10]): d["attendanceGroupId"] for d in days if d.get("attendanceGroupId")}
        known = groups if groups is not None else (await api.list_groups(token) if group_of else [])
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError):
        return
    names = {g["id"]: g.get("name") or g.get("code") for g in known}
    for r in rows:
        r["group"] = names.get(group_of.get((r["employeeId"], (r["date"] or "")[:10])))


def _offer_rows(result: PreviewResult, rows: list[dict], date_from: str, date_to: str) -> PreviewResult:
    """逐条明细放不下时，把全部行做成 Excel、给一次性下载链接；放得下就不生成。文件不进预览令牌。"""
    if not result.structured.get("truncated"):
        return result
    name = f"例外排班预览-{date_from}" + (f"至{date_to}" if date_to != date_from else "") + ".xlsx"
    url = export.issue_link(DownloadEntry(user_id=None, kind="schedule_override_rows", path="", params=[], access_token="", issued_at=0.0,
                                          content=override_workbook(attention_first(rows)), filename=name, media_type=MEDIA_TYPE))
    result.structured["detailDownload"] = {"url": url, "expiresInSeconds": export.LINK_SECONDS}
    result.text_summary += f"\n完整名单（{len(rows)} 行）可下载 Excel：{url}（10 分钟内有效、只能下一次）"
    return result


async def preview_schedule_override(api, token, p, periods):
    date_from = p["date_from"]
    date_to = p.get("date_to", date_from)
    shift_id = (await resolve.shift(api, token, p["shift"]))["id"] if p.get("shift") else None
    scope_zh = p.get("scope") or "员工"
    if scope_zh not in _SCOPES:
        raise resolve.ResolveError(f"不认识的范围「{scope_zh}」，可选：{'、'.join(_SCOPES)}")

    if scope_zh == "考勤组":
        groups: list[dict] | None = [await resolve.group(api, token, name) for name in p.get("groups") or []]
        target_ids = [g["id"] for g in groups]
        emps: list[dict] = []
    else:
        groups = None
        emps = await resolve.employees(api, token, list(p.get("employees") or []))
        target_ids = [e["id"] for e in emps]

    body = {"scope": _SCOPES[scope_zh], "targetIds": target_ids, "from": date_from, "to": date_to,
            "kind": parse_label("override_kind", p["kind"]), "shiftId": shift_id, "reason": p.get("reason")}
    try:
        plan = await api.preview_schedule_overrides(token, body)
    except BackendError as err:
        if err.code == SHIFT_REQUIRED and groups is not None and shift_id is None:
            return await _group_refusal(api, token, groups, date_from, date_to, body)
        raise
    rows = override_rows(plan)
    punch_lines: list[str] = []
    punched: dict = {}
    if label("override_kind", body["kind"]) in _REST_KINDS and plan.get("changedDays", 0) > 0:
        punch_lines, punched = await _rest_punches(api, token, rows, groups)
    await _attach_groups(api, token, rows, groups, date_from, date_to)
    text, s = render_schedule_overrides(plan, rows, periods, emps)
    s.update(punched)
    result = await _outcome(api, token, "\n".join([text, *punch_lines]), s, rows, groups, date_from, date_to, body)
    return _offer_rows(result, rows, date_from, date_to)


async def _outcome(api, token, text: str, s: dict, rows: list[dict], groups, date_from: str, date_to: str, body: dict) -> PreviewResult:
    if s["unresolvedDays"] > 0:
        unresolved = [r for r in rows if r["unresolved"]]
        s["shiftOptions"] = await _shift_options(api, token, groups, unresolved, date_from, date_to)
        if s["changedDays"] == 0:
            return _refusal(s, rows, s["shiftOptions"], body)
        # 能改的天照常预览出令牌；改不了的那几天先说清，并给出与拒绝时一样的班次选项
        s["currentShifts"] = _current_shifts(unresolved)
        prefix = (f"其中 {s['unresolvedDays']} 天没给班次、这次登记不上（明细见上）。"
                  + _next_step(s["currentShifts"], s["shiftOptions"]) + "其余能改的天照下面提交：")
        return PreviewResult(text, s, {"body": body}, next_prefix=prefix)
    if s["changedDays"] == 0:
        # 排班眼下已经一样也照样能登记：例外排班的用处之一就是先钉住这几天，再改日历或考勤组时它们不跟着变
        text = ("现在的排班已经是这样，登记后会作为例外排班保存下来；之后改节假日日历或考勤组的作息，这几天仍按这里登记的排。\n" + text)
        return PreviewResult(text, s, {"body": body}, next_prefix="只是钉住排班，数字不变。")
    return PreviewResult(text, s, {"body": body})


async def execute_schedule_override(api, token, payload):
    return await api.create_schedule_overrides(token, payload["body"])


register(ChangeKind("schedule_override", "Attendance.Schedules.Generate", preview_schedule_override, execute_schedule_override,
                    "scope?（员工 / 考勤组，默认员工）, employees[]（scope=员工时）, groups[]（scope=考勤组时）, date_from, date_to?（默认 = date_from）, "
                    "kind（上班 / 休息 / 调休（算出勤）：不上班但计入应出勤与总出勤）, shift?（上班时的班次：按员工登记时不给＝随考勤组，每天按这个人当天所在考勤组的上班班次，月中换组前的日子仍按原来的组；按考勤组登记、或循环排班的组在休息日必须给）, reason?"))
