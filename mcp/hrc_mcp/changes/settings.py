from ..backend import BackendError
from ..config_text import hm
from ..labels import options, parse_label
from ..tenant_settings import BY_KEY, FIELDS, Field, RECALC, RESCHEDULE, SUMMARIZE, show
from . import ChangeKind, PreviewResult, register, resolve
from .config import parse_clock

PERMISSION = "Attendance.Settings.Update"
_NEEDS_RUN = (RECALC, SUMMARIZE, RESCHEDULE)
_ON_OFF = {"开": True, "关": False, "开启": True, "关闭": False, "打开": True}


def _refuse(text: str, basis: str = "", next_step: str = "") -> PreviewResult:
    return PreviewResult(text, {"refused": True}, {}, blocked=True, block_reason="refused", refuse_basis=basis, refuse_next=next_step)


def _parse(field: Field, value):
    """HR 的写法换成后端的值；认不出抛 ValueError（带上该怎么写）。范围由后端校验，这里不抄一份。"""
    k = field.kind
    if k == "bool":
        if isinstance(value, bool):
            return value
        if isinstance(value, str) and value.strip() in _ON_OFF:
            return _ON_OFF[value.strip()]
        raise ValueError("写 开 / 关")
    if value is None:
        if k.endswith("?") or k in ("group", "text"):
            return "" if k == "text" else None
        raise ValueError("这一项必填，不能留空")
    if k in ("int", "int?"):
        if isinstance(value, bool) or not isinstance(value, int):
            raise ValueError("写整数")
        return value
    if k == "decimal?":
        if isinstance(value, bool) or not isinstance(value, (int, float)):
            raise ValueError("写数字，如 0.5")
        return value
    if k == "time":
        clock = parse_clock(value) if isinstance(value, str) and "次日" not in value else None
        if not clock or "." in clock:
            raise ValueError("写 HH:mm，如 12:00")
        return clock
    if k == "text":
        if not isinstance(value, str):
            raise ValueError("写文字")
        return value.strip()
    if k in ("leave_types", "pay_types"):
        table = "leave_type" if k == "leave_types" else "pay_type"
        if not isinstance(value, list) or not all(isinstance(v, str) for v in value):
            raise ValueError(f"写成中文名列表，可选：{' / '.join(options(table))}；一个都不选写 []")
        try:
            return sorted({parse_label(table, v.strip()) for v in value})
        except KeyError as err:
            raise ValueError(f"「{err.args[0]}」不认识，可选：{' / '.join(options(table))}") from None
    return value


def _same(field: Field, a, b) -> bool:
    if field.kind in ("leave_types", "pay_types"):
        return sorted(a or []) == sorted(b or [])
    if field.kind == "time":
        return hm(a) == hm(b)
    if field.kind == "text":
        return (a or "") == (b or "")
    if field.kind == "decimal?" and a is not None and b is not None:
        return float(a) == float(b)
    return a == b


def _name(names: dict[str, str], value) -> str | None:
    return names.get(value) if isinstance(value, str) else None


async def _group_names(api, token) -> dict[str, str]:
    return {g["id"]: g.get("name") for g in await api.list_groups(token)}


async def preview(api, token, p, periods):
    changes = p.get("changes")
    keys = "、".join(f"{f.label}（{f.key}）" for f in FIELDS)
    if not isinstance(changes, dict) or not changes:
        return _refuse("没说要改哪一项。可改的项：" + keys + "。", "预览需要知道改哪一项、改成什么。", "说清要改哪一项和改成什么再来。")
    unknown = [k for k in changes if k not in BY_KEY]
    if unknown:
        return _refuse(f"不认识这些设置：{'、'.join(map(str, unknown))}，整个改动都不会提交。可改的项：{keys}。")
    parsed = {}
    for key, value in changes.items():
        field = BY_KEY[key]
        if field.kind == "group" and value is not None:
            parsed[key] = (await resolve.group(api, token, str(value)))["id"]
            continue
        try:
            parsed[key] = _parse(field, value)
        except ValueError as err:
            return _refuse(f"{field.label}「{value}」：{err}。", "值的写法不对。", "按上面的写法改好再预览。")
    current = await api.get_settings(token) or {}
    names = await _group_names(api, token) if "default_attendance_group" in parsed else {}
    diffs = []
    for key, new in parsed.items():
        field = BY_KEY[key]
        old = current.get(field.dto)
        if not _same(field, old, new):
            diffs.append({"field": key, "label": field.label, "from": show(field, old, _name(names, old)), "to": show(field, None if new == "" else new, _name(names, new)),
                          "effect": field.effect})
    if not diffs:
        shown = "；".join(f"{BY_KEY[k].label}：{show(BY_KEY[k], current.get(BY_KEY[k].dto), _name(names, current.get(BY_KEY[k].dto)))}" for k in parsed)
        return _refuse(f"已经是这样了：{shown}。不提交，也不发令牌。", "给的值和现状一样。", "不需要改；要改别的项再说。")
    changed = [d["field"] for d in diffs]
    effects = {d["effect"] for d in diffs}
    text = ("模块设置将改（整个租户共用，不分考勤组）：\n" + "\n".join(f"  - {d['label']}：{d['from']} → {d['to']}（{d['effect']}）" for d in diffs)
            + "\n模块设置不分版本：提交后已核算的日子不会自动跟着变，按上面每项说的生效。")
    pending = [d for d in diffs if d["effect"] in _NEEDS_RUN]
    after = "已提交。" + ("已核算的结果还是旧设置算的：" + "；".join(f"{d['label']}{d['effect']}" for d in pending)
                         + "。要不要重算或重新汇总（hrc_recalculate，只汇总带 summarize_only=true）、哪几个月，由 HR 决定。" if pending else "这几项都不用重算。")
    structured = {"fieldChanges": diffs, "needsRecalculation": bool(effects & set(_NEEDS_RUN)), "afterApply": after}
    payload = {"changes": {BY_KEY[k].dto: parsed[k] for k in changed}, "base": {BY_KEY[k].dto: current.get(BY_KEY[k].dto) for k in changed}}
    return PreviewResult(text, structured, payload)


async def execute(api, token, payload):
    """重新读一次设置，只覆盖这次改的项；预览之后别人改过同一项就拒绝，免得拿旧的预览盖掉别人的修改。"""
    fresh = await api.get_settings(token) or {}
    by_dto = {f.dto: f for f in FIELDS}
    stale = [by_dto[d].label for d, old in payload["base"].items() if not _same(by_dto[d], fresh.get(d), old)]
    if stale:
        raise BackendError(409, None, f"预览之后有人改过「{'、'.join(stale)}」，没有提交；请重新预览")
    await api.update_settings(token, {**fresh, **payload["changes"]})
    return {}


register(ChangeKind("settings_update", PERMISSION, preview, execute,
                    "changes{设置键: 新值}（键见 hrc_describe_config 模块设置返回的 fields[].key；开关写 true/false，可空项写 null 即未设，时刻写 HH:mm，"
                    "假别、计薪方式写中文名列表，默认考勤组写名称，null 即不指定）", needs_periods=False))
