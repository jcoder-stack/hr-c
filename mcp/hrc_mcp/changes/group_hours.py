"""HR 说的是考勤组（「这个组 12 月起 9 点上班」），时间却存在班次上：认出该改哪个班次，从那天起新增一版；
班次有别的组共用时由 HR 定都改还是只改这个组。"""
from ..backend import BackendError
from ..config_text import hm
from ..labels import label
from ..tools.describe.common import today
from . import ChangeKind, PreviewResult, config, examples, register, resolve, shift_check
from . import pattern as patterns
from .clock import minutes
from .config import SHIFT_FIELDS, SHIFT_LABELS, _refuse
from .render import render_config_impact

SCOPE_ALL, SCOPE_ONE = "所有用这个班次的组", "只改这个组"
NEW_SHIFT = "00000000-0000-0000-0000-000000000000"
_CHANGE_KEYS = tuple(k for k in SHIFT_LABELS if k not in ("name", "segments"))


async def _rules_from(api, token, group: dict, on: str) -> list[dict]:
    """这个组从 on 起会用到的各版规则（on 那天的一版，加之后的各版）。"""
    out = [group if len(group.get("versions") or []) <= 1 else await api.get_group_version(token, group["id"], on)]
    for v in group.get("versions") or []:
        if v.get("effectiveFrom") and v["effectiveFrom"] > on:
            out.append(await api.get_group_version(token, group["id"], v["effectiveFrom"]))
    return out


def _used(rules: dict) -> list[str]:
    return patterns.referenced(rules.get("workPattern") or {}, rules.get("shiftMatch"))


async def _others(api, token, group_id: str, shift_id: str, on: str) -> list[str]:
    out = []
    for g in await api.list_groups(token):
        if g["id"] == group_id or g.get("isActive") is False:
            continue
        if any(shift_id in _used(r) for r in await _rules_from(api, token, g, on)):
            out.append(g["name"])
    return out


def _brief(s: dict) -> str:
    segments = "、".join(f"{hm(x['start'])}–{hm(x['end'])}" for x in s.get("segments") or [])
    return segments or (f"{hm(s['flexInStart'])}–{hm(s['flexInEnd'])} 到" if s.get("flexInStart") else "没有固定时间")


def _hours_to_changes(base: dict, p: dict) -> dict | PreviewResult:
    changes = dict(p.get("changes") or {})
    if unknown := [k for k in changes if k not in _CHANGE_KEYS]:
        return _refuse(f"不认识这些字段：{'、'.join(map(str, unknown))}。可改：" + "、".join(f"{SHIFT_LABELS[k]}（{k}）" for k in _CHANGE_KEYS) + "；上下班时间用 start / end，多段用 segments。")
    if "segments" in p:
        changes["segments"] = p["segments"]
    if "start" in p or "end" in p:
        if "segments" in p:
            return _refuse("segments 和 start / end 只能给一种。")
        if label("shift_type", base["type"]) != "固定班":
            return _refuse(f"「{base['name']}」是{label('shift_type', base['type'])}，没有固定的上下班时间。", "弹性班改的是到岗区间与净工时。",
                           "问 HR 到岗从几点到几点，用 changes 的 flex_in_start / flex_in_end。")
        if "start" not in p or "end" not in p:
            given, asked = ("上班", "下班") if "start" in p else ("下班", "上班")
            return _refuse(f"只说了{given}时间。「{base['name']}」现在 {_brief(base)}，{asked}时间跟着变吗？", "工时会不会变由 HR 定，这里不推。",
                           f"问 HR {asked}改成几点；不变就把现在的时间原样给上，start 与 end 一起再预览。")
        segments = [{"start": s["start"], "end": s["end"]} for s in base["segments"]]
        segments[0]["start"], segments[-1]["end"] = p["start"], p["end"]
        changes["segments"] = segments
    if not changes:
        return _refuse("没说改成什么。", "预览需要知道改成什么。", "问 HR 上班、下班改成几点（start / end），或迟到容忍、加班起算等（changes）。")
    if (bad := config._check_shift_values(changes)) is not None:
        return bad
    return changes


def _unchanged(base: dict, body: dict, changes: dict) -> str:
    """改了上下班时间，跟着班次走的几项没改：列出来让 HR 看要不要一起改。"""
    if "segments" not in changes:
        return ""
    rows = [("午休", ("lunch_start", "lunch_end"), ("lunchStart", "lunchEnd")), ("打卡窗口", ("punch_window_start", "punch_window_end"), ("punchWindowStart", "punchWindowEnd")),
            ("加班起算时刻", ("overtime_start_time",), ("overtimeStartTime",))]
    kept = [f"{word} {'–'.join(hm(body[d]) for d in dtos)}" for word, keys, dtos in rows if not set(keys) & set(changes) and all(body.get(d) for d in dtos)]
    if body.get("restBreaks") and "rest_breaks" not in changes:
        kept.append(f"班内休息 {config.breaks_text(body['restBreaks'])}")
    out = f"没跟着改的：{'、'.join(kept)}；要一起改请 HR 说。" if kept else ""
    overtime, segments = body.get("overtimeStartTime"), body.get("segments") or []
    if overtime and segments and "overtime_start_time" not in changes and minutes(overtime) < minutes(segments[-1]["end"]):
        out += f"注意：加班从 {hm(overtime)} 起算，早于新的下班 {hm(segments[-1]['end'])}，下班前的这段会算成加班。"
    if any(hm(x[k]) in (body.get("name") or "") for x in base.get("segments") or [] for k in ("start", "end")):
        out += f"班次名称「{body['name']}」里写着原来的时间，名称不会自动改；要改名由 HR 定（shift_update 的 name，带同一个生效日）。"
    return out


def _match_note(rules: dict, shift_id: str, body: dict, changes: dict) -> str:
    """改后的上班时间落在打卡匹配的时段外，到岗的卡就认不到这个班次。"""
    candidate = next((c for c in (rules.get("shiftMatch") or {}).get("candidates") or [] if c.get("shiftId") == shift_id), None)
    if candidate is None or "segments" not in changes:
        return ""
    start, low, high = minutes(body["segments"][0]["start"]), minutes(candidate["windowStart"]), minutes(candidate["windowEnd"])
    if any(low <= start + day < high for day in (0, 1440)):
        return ""
    return (f"注意：这个组按打卡匹配班次，这个班次的时段是 {hm(candidate['windowStart'])}–{hm(candidate['windowEnd'])}，新的上班 {hm(body['segments'][0]['start'])} 不在里面，"
            "要不要一起改由 HR 定（attendance_group_update 的 shift_match）。")


def _pick_shift(rules: dict, p: dict, by_id: dict[str, dict], wanted: dict | None, group_name: str) -> str | PreviewResult:
    used = _used(rules)
    if wanted is not None:
        if wanted["id"] not in used:
            return _refuse(f"考勤组「{group_name}」那天没有用班次「{wanted['name']}」，用的是：{'、'.join(by_id[i]['name'] for i in used if i in by_id)}。", "改的要是这个组用着的班次。", "问清 HR 改哪个班次。")
        return wanted["id"]
    if len(used) != 1:
        return _refuse(f"考勤组「{group_name}」那天用着 {len(used)} 个班次：" + "、".join(f"{by_id[i]['name']}（{_brief(by_id[i])}）" for i in used if i in by_id) + "。",
                       "不知道改哪一个。", "问 HR 改哪个班次，用 shift 给出名称再预览。")
    return used[0]


def _swap(rules: dict, old: str, new: str) -> dict:
    pattern = dict(rules["workPattern"])
    pattern["shiftId"] = new if pattern.get("shiftId") == old else pattern.get("shiftId")
    pattern["sequence"] = [new if i == old else i for i in pattern.get("sequence") or []]
    match = rules.get("shiftMatch")
    if match:
        match = {**match, "candidates": [{**c, "shiftId": new} if c.get("shiftId") == old else c for c in match.get("candidates") or []]}
    return {"workPattern": pattern, "shiftMatch": match}


async def preview_group_hours(api, token, p, periods):
    group = await resolve.group(api, token, p["group"])
    if not p.get("effective_from"):
        return _refuse("没说从哪天开始。", "生效日由 HR 定，这里不替 HR 选。", "问清 HR 从哪天开始，用 effective_from（YYYY-MM-DD）再预览。")
    on = str(p["effective_from"]).strip()
    current = await api.get_group(token, group["id"])
    picked = await config.pick_version(current, {"effective_from": on}, f"考勤组「{current['name']}」", lambda d: api.get_group_version(token, group["id"], d))
    if isinstance(picked, PreviewResult):
        return picked
    rules, group_version = picked
    by_id = {s["id"]: s for s in await api.list_shifts(token)}
    wanted = await resolve.shift(api, token, str(p["shift"])) if p.get("shift") else None
    shift_id = _pick_shift(rules, p, by_id, wanted, current["name"])
    if isinstance(shift_id, PreviewResult):
        return shift_id
    shift = await api.get_shift(token, shift_id)
    base, version = await config.pick_version(shift, {"effective_from": on}, f"班次「{shift['name']}」", lambda d: api.get_shift_version(token, shift_id, d))
    changes = _hours_to_changes(base, p)
    if isinstance(changes, PreviewResult):
        return changes
    diffs = config._shift_changes(base, changes)
    if not diffs:
        return config._no_change(config._shift_current(base, changes), version)
    scope = p.get("scope")
    if scope not in (None, SCOPE_ALL, SCOPE_ONE):
        return _refuse(f"scope 只能写「{SCOPE_ALL}」或「{SCOPE_ONE}」。")
    others = await _others(api, token, group["id"], shift_id, on)
    if others and scope is None:
        return _refuse(f"考勤组「{current['name']}」用的班次「{base['name']}」（{_brief(base)}）还有别的组在用：{'、'.join(others)}。改这个班次，这些组从 {on} 起也跟着变。",
                       "都改还是只改这个组由 HR 定。",
                       f"问 HR：都改（scope={SCOPE_ALL}），还是只改这个组（scope={SCOPE_ONE}，另建一个班次，再给新班次的编码和名称 new_shift_code / new_shift_name；已有合适班次就用 attendance_group_update 换过去）。")
    body = config._with_version(config._shift_body(base, changes), version)
    await shift_check.check(api, token, body)
    if scope == SCOPE_ONE and others:
        return await _only_this_group(api, token, p, periods, current, rules, group_version, shift_id, base, body, changes, diffs)
    impact = await api.preview_shift_update(token, shift_id, body)
    text, s = render_config_impact(impact, periods, f"班次「{base['name']}」", diffs)
    s["version"] = version
    who = f"考勤组「{current['name']}」" + (f"以及 {'、'.join(others)}" if others else "（没有别的组用这个班次）")
    head = f"{who}的上下班时间在班次「{base['name']}」上，改的是它。改哪一版：{version['scope']}。\n"
    extra = [_unchanged(base, body, changes), _match_note(rules, shift_id, body, changes), await examples.shift_effect(api, token, body, shift_id, show_examples=True, show_overtime=True),
             "单独把某天排成这个班次的人，那些日子也跟着变。"]
    return PreviewResult(head + text + "\n" + "\n".join(x for x in extra if x), s, {"shiftId": shift_id, "body": body})


async def _only_this_group(api, token, p, periods, current, rules, group_version, shift_id, base, shift_body, changes, diffs):
    code, name = p.get("new_shift_code"), p.get("new_shift_name")
    if not code or not name:
        return _refuse("只改这个组要另建一个班次，还没说新班次的编码和名称。", "编码和名称由 HR 定。", "问 HR 新班次叫什么、编码是什么（new_shift_code / new_shift_name），再预览。")
    new_shift = {k: shift_body.get(k) for k in SHIFT_FIELDS} | {"code": code, "name": name, "recalculateAfterSave": False}
    group_body = {k: rules.get(k) for k in config.GROUP_FIELDS} | _swap(rules, shift_id, NEW_SHIFT)
    group_body = config._with_version({**group_body, "recalculateAfterSave": False}, group_version)
    impact = await api.preview_group_update(token, current["id"], group_body)
    text, s = render_config_impact(impact, periods, f"考勤组「{current['name']}」", [{"field": "shift", "label": "班次", "from": base["name"], "to": f"{name}（新建）"}])
    s["version"] = group_version
    effect = await examples.effect(api, token, {**group_body, "workPattern": rules["workPattern"], "shiftMatch": None}, [{**new_shift, "id": shift_id}],
                                   examples.start_day(group_version["effectiveFrom"], today()), show_calendar=False)
    head = (f"只改考勤组「{current['name']}」：照着「{base['name']}」新建班次「{name}」（{code}），改 " + "；".join(f"{d['label']} {d['from']} → {d['to']}" for d in diffs)
            + f"；考勤组改用新班次。改考勤组的哪一版：{group_version['scope']}。原班次和别的组不变。\n")
    return PreviewResult(head + text + "\n" + "\n".join(x for x in (_unchanged(base, {**shift_body, "name": name}, changes), _match_note(rules, shift_id, shift_body, changes), effect) if x), s,
                         {"newShift": new_shift, "oldShiftId": shift_id, "groupId": current["id"], "body": group_body})


async def execute_group_hours(api, token, payload):
    if "newShift" not in payload:
        return await api.update_shift(token, payload["shiftId"], payload["body"])
    created = await api.create_shift(token, payload["newShift"])
    body = {**payload["body"], **_swap(payload["body"], NEW_SHIFT, created["id"])}
    try:
        return await api.update_group(token, payload["groupId"], body)
    except BackendError as err:
        raise type(err)(err.status, err.code, f"新班次「{created.get('name')}」已建好，但考勤组没改成：{err.message}。考勤组仍用原班次；处理后用 attendance_group_update 换到新班次，不要再建一次") from err


register(ChangeKind("group_hours_update", "Attendance.Shifts.Update", preview_group_hours, execute_group_hours,
                    "group, effective_from（YYYY-MM-DD，必填，由 HR 定）, start?/end?（上班、下班，一起给；次日写「次日HH:mm」）, segments?（多段时整组给 [{start,end}]）, "
                    "changes{" + "?, ".join(_CHANGE_KEYS) + "?}?（写法同 shift_update）, shift?（这个组用着几个班次时说改哪个）, "
                    f"scope?（班次有别的组共用时必填：{SCOPE_ALL} / {SCOPE_ONE}）, new_shift_code?/new_shift_name?（只改这个组时必填）。"
                    "HR 说「某考勤组从某天起几点上下班 / 迟到容忍 / 加班起算改成…」用这个：自动找到班次并从那天起新增一版"))
