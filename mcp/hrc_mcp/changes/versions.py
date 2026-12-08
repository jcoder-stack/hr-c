"""规则版本：各版之间的差别、删除一版。"""
from ..backend import BackendError
from . import ChangeKind, PreviewResult, config, register, resolve
from . import pattern as patterns
from .config import EARLIEST, GROUP_MAP, SHIFT_LABELS, SHIFT_MAP, label_of
from .render import render_config_impact


def group_diff(old: dict, new: dict, names: dict[str, str], calendars: dict[str, str]) -> list[dict]:
    values = {key: new.get(dto) for key, dto in GROUP_MAP.items()}
    values["settlement_mode"] = label_of("settlement_mode", new.get("settlementMode"))
    values["shift_match"] = new.get("shiftMatch")
    values["overtime_rules"] = new.get("overtimeRules") or []
    values["workPattern"] = new.get("workPattern") or {}
    return config._group_changes(old, values, [{"id": i, "name": n} for i, n in names.items()], calendars)


def shift_diff(old: dict, new: dict) -> list[dict]:
    out = []
    if config._seg_text(old.get("segments")) != config._seg_text(new.get("segments")):
        out.append({"field": "segments", "label": SHIFT_LABELS["segments"], "from": config._seg_text(old.get("segments")), "to": config._seg_text(new.get("segments"))})
    if (was := config.breaks_text(old.get("restBreaks"))) != (now := config.breaks_text(new.get("restBreaks"))):
        out.append({"field": "rest_breaks", "label": SHIFT_LABELS["rest_breaks"], "from": was, "to": now})
    for key, dto in SHIFT_MAP.items():
        if config._hhmm(old.get(dto)) != config._hhmm(new.get(dto)):
            out.append({"field": key, "label": SHIFT_LABELS[key], "from": config._show(key, old.get(dto)), "to": config._show(key, new.get(dto))})
    return out


def _text(diffs: list[dict]) -> str:
    return "；".join(f"{d['label']}：{d['from']} → {d['to']}" for d in diffs) or "规则没有不同"


async def _names(api, token) -> tuple[dict[str, str], dict[str, str]]:
    names = {s["id"]: s.get("name") or s.get("code") for s in await api.list_shifts(token)}
    try:
        return names, config._calendar_names(await api.list_calendars(token))
    except BackendError:
        return names, {}


async def history(api, token, kind: str, row: dict) -> list[str]:
    """逐版说与上一版比改了什么；只有一版时为空。"""
    starts = [v.get("effectiveFrom") for v in row.get("versions") or []]
    if len(starts) < 2:
        return []
    get = api.get_group_version if kind == "group" else api.get_shift_version
    names, calendars = await _names(api, token) if kind == "group" else ({}, {})
    lines, before = [], None
    for start in starts:
        rules = await get(token, row["id"], start or EARLIEST)
        word = f"{start} 起" if start else "从一开始"
        if before is None:
            lines.append(f"{word}的一版：最早的一版")
        else:
            lines.append(f"{word}的一版，与上一版比：{_text(group_diff(before, rules, names, calendars) if kind == 'group' else shift_diff(before, rules))}")
        before = rules
    return lines


def _target(current: dict, p: dict, noun: str) -> tuple[str | None, int] | PreviewResult:
    versions = current.get("versions") or []
    starts = [v.get("effectiveFrom") for v in versions]
    listed = f"现有 {len(versions)} 版：{config._versions_text(versions)}。"
    if len(starts) < 2:
        return config._refuse(f"{noun}只有一版规则，不能删。", "至少要留一版。", "不再使用整个组或班次，在 HR.C 界面停用或删除。")
    eff = p.get("effective_from")
    if eff is None and p.get("undated_version") is not True:
        return config._refuse(f"没说删哪一版。{listed}", "删哪一版由 HR 定。", "问清 HR：effective_from 写那一版的生效日；从一开始的那一版给 undated_version: true。")
    if eff not in starts:
        return config._refuse(f"{noun}没有这一版。{listed}", "要删的那一版不存在。", "按上面列出的生效日说清删哪一版。")
    return eff, starts.index(eff)


async def _preview_delete(api, token, p, periods, kind: str) -> PreviewResult:
    group = kind == "group"
    match = await (resolve.group if group else resolve.shift)(api, token, p[kind])
    current = await (api.get_group if group else api.get_shift)(token, match["id"])
    noun = f"{'考勤组' if group else '班次'}「{current['name']}」"
    picked = _target(current, p, noun)
    if isinstance(picked, PreviewResult):
        return picked
    eff, index = picked
    starts = [v.get("effectiveFrom") for v in current["versions"]]
    get = api.get_group_version if group else api.get_shift_version
    old = await get(token, match["id"], eff or EARLIEST)
    heir = index - 1 if index else 1
    new = await get(token, match["id"], starts[heir] or EARLIEST)
    names, calendars = await _names(api, token) if group else ({}, {})
    diffs = group_diff(old, new, names, calendars) if group else shift_diff(old, new)
    # 删除后那些日子改用相邻一版，等于把这一版改成相邻一版：影响面借用修正这一版的预览来算
    fields = config.GROUP_FIELDS if group else config.SHIFT_FIELDS
    body = {**{k: new.get(k) for k in fields}, "effectiveFrom": eff, "undatedVersion": eff is None, "recalculateAfterSave": False}
    impact = await (api.preview_group_update if group else api.preview_shift_update)(token, match["id"], body)
    text, s = render_config_impact(impact, periods, noun, diffs)
    text = text.replace("（提交后重算才会变）", "（提交后系统自动重算，数字会变）")
    word = lambda d: f"{d} 起的一版" if d else "从一开始的一版"  # noqa: E731
    until = starts[index + 1] if index + 1 < len(starts) else None
    days = (f"{eff} 起" if eff and index else "最早") + (f"到 {until} 前一天" if until else "以后")
    s.update(needsRecalculation=False, autoRecalculates=True,
             afterApply="已删除，不能恢复。系统已对受影响的未封账周期自动重算，完成后数字才会变；用 hrc_describe_config 核对剩下的版本。")
    head = f"删除{noun}{word(eff)}：{days}的日子改按{word(starts[heir])}的规则算。删除后不能恢复，提交时系统自动重算受影响的日子。"
    if group and patterns._type(old.get("workPattern") or {}) != patterns._type(new.get("workPattern") or {}):
        head += f"\n{config.ANCHOR_WARNING}"
    return PreviewResult(f"{head}\n{text}", s, {"id": match["id"], "effectiveFrom": eff})


async def preview_group_version_delete(api, token, p, periods):
    return await _preview_delete(api, token, p, periods, "group")


async def preview_shift_version_delete(api, token, p, periods):
    return await _preview_delete(api, token, p, periods, "shift")


async def execute_group_version_delete(api, token, payload):
    return _skipped(await api.delete_group_version(token, payload["id"], payload["effectiveFrom"]))


async def execute_shift_version_delete(api, token, payload):
    return _skipped(await api.delete_shift_version(token, payload["id"], payload["effectiveFrom"]))


def _skipped(result) -> dict:
    codes = [p.get("periodCode") for p in (result or {}).get("items") or []]
    return {"detail": f"没能排上重算的周期：{'、'.join(codes)}，稍后要手动重算"} if codes else {}


_DOC = "effective_from?（要删的那一版的生效日）, undated_version?（true=删从一开始的那一版）。删后那些日子改按相邻一版算，不能恢复，提交时自动重算"
register(ChangeKind("attendance_group_version_delete", "Attendance.AttendanceGroups.Update", preview_group_version_delete, execute_group_version_delete, "group, " + _DOC))
register(ChangeKind("shift_version_delete", "Attendance.Shifts.Update", preview_shift_version_delete, execute_shift_version_delete, "shift, " + _DOC))
