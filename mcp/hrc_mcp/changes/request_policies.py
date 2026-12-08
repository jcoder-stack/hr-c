from ..labels import label, options, parse_label
from ..tools.describe.request_policies import _row, _rule
from . import ChangeKind, PreviewResult, register

PERMISSION = "Attendance.RequestPolicies.Update"
_LEAVE = 0
# 字段中文名取【配置】→【申请口径】页的叫法
LABELS = {"duration_basis": "天数口径", "unit": "单位", "minimum_minutes": "起步时长（分钟）", "rounding_minutes": "步长（分钟）", "rounding_mode": "取整方向",
          "deduct_lunch": "扣除午休", "minimum_days": "起步（按天）", "count_outside_shift": "班外照单据计入"}
DTO = {"duration_basis": "durationBasis", "unit": "unit", "minimum_minutes": "minimumMinutes", "rounding_minutes": "roundingMinutes", "rounding_mode": "roundingMode",
       "deduct_lunch": "deductLunch", "minimum_days": "minimumHalfDays", "count_outside_shift": "countOutsideShift"}
LEAVE_ONLY = ("duration_basis", "unit", "minimum_days", "count_outside_shift")
BODY = ("kind", "leaveType", "durationBasis", "minimumMinutes", "roundingMinutes", "roundingMode", "deductLunch", "unit", "minimumHalfDays", "countOutsideShift")
_UNIT_ALIASES = {"小时": "按小时", "天": "按天"}


def _refuse(text: str, basis: str = "", next_step: str = "") -> PreviewResult:
    return PreviewResult(text, {"refused": True}, {}, blocked=True, block_reason="refused", refuse_basis=basis, refuse_next=next_step)


def _target(text: str) -> tuple[int, int | None]:
    """「请假·事假」「事假」「外出」「出差」→（申请类型，假别）；认不出抛 ValueError。"""
    t = (text or "").strip()
    for sep in ("·", "-", "/", " "):
        if t.startswith("请假" + sep):
            t = t[len("请假" + sep):].strip()
            break
    if t in ("外出", "出差"):
        return parse_label("request_kind", t), None
    try:
        return _LEAVE, parse_label("leave_type", t)
    except KeyError:
        raise ValueError(t) from None


def _parse(key: str, value):
    if key in ("deduct_lunch", "count_outside_shift"):
        if not isinstance(value, bool):
            raise ValueError("写 true / false")
        return value
    if key in ("minimum_minutes", "rounding_minutes"):
        if isinstance(value, bool) or not isinstance(value, int):
            raise ValueError("写整数分钟，0 即不设")
        return value
    if key == "minimum_days":
        halves = {0: 0, 0.5: 1, 1: 2}
        if isinstance(value, bool) or value not in halves:
            raise ValueError("写 0、0.5 或 1")
        return halves[value]
    table = {"duration_basis": "leave_duration_basis", "unit": "policy_unit", "rounding_mode": "rounding_mode"}[key]
    try:
        return parse_label(table, _UNIT_ALIASES.get(str(value).strip(), str(value).strip()))
    except KeyError:
        raise ValueError(f"可选：{' / '.join(options(table))}") from None


_TABLES = {"duration_basis": "leave_duration_basis", "unit": "policy_unit", "rounding_mode": "rounding_mode"}


def _show(key: str, value) -> str:
    if key in _TABLES:
        return label(_TABLES[key], value)
    if key == "minimum_days":
        return f"{(value or 0) / 2:g}"
    if isinstance(value, bool):
        return "开" if value else "关"
    return str(value)


async def preview(api, token, p, periods):
    changes = p.get("changes")
    try:
        kind, leave = _target(str(p["policy"]))
    except ValueError as err:
        return _refuse(f"「{err}」不是申请类型或假别。写成「请假·事假」「事假」「外出」「出差」；假别可选：{' / '.join(options('leave_type'))}。")
    if not isinstance(changes, dict) or not changes:
        return _refuse("没说要改哪一项。可改的项：" + "、".join(f"{v}（{k}）" for k, v in LABELS.items()) + "。", "预览需要知道改哪一项、改成什么。", "说清要改哪一项和改成什么再来。")
    unknown = [k for k in changes if k not in LABELS]
    if unknown:
        return _refuse(f"不认识这些字段：{'、'.join(map(str, unknown))}，整个改动都不会提交。可改的项：" + "、".join(f"{v}（{k}）" for k, v in LABELS.items()) + "。")
    if kind != _LEAVE and (only := [LABELS[k] for k in changes if k in LEAVE_ONLY]):
        return _refuse(f"{'、'.join(only)}只有请假口径才有，外出、出差没有。")
    parsed = {}
    for key, value in changes.items():
        try:
            parsed[key] = _parse(key, value)
        except ValueError as err:
            return _refuse(f"{LABELS[key]}「{value}」：{err}。", "值的写法不对。", "按上面的写法改好再预览。")
    policies = await api.list_request_policies(token)
    # 后端枚举可能是整数也可能是英文名，统一比中文名
    same_leave = (lambda x: x.get("leaveType") is None) if leave is None else (lambda x: x.get("leaveType") is not None and label("leave_type", x["leaveType"]) == label("leave_type", leave))
    current = next((x for x in policies if label("request_kind", x.get("kind")) == label("request_kind", kind) and same_leave(x)), None)
    target = label("request_kind", kind) + (f"·{label('leave_type', leave)}" if leave is not None else "")
    if current is None:
        return _refuse(f"{target}还没有口径，没有可改的。", "对话里只改已有的口径；新建、删除口径不经对话。",
                       "到【配置】→【申请口径】页新建这条口径（没配口径的类型按原始时长计入）。")
    body = {k: current.get(k) for k in BODY}
    for key, value in parsed.items():
        body[DTO[key]] = value
    before, after = _rule(_row(current)), _rule(_row(body))
    diffs = [{"field": k, "label": LABELS[k], "from": _show(k, current.get(DTO[k])), "to": _show(k, body[DTO[k]])} for k in parsed if _show(k, current.get(DTO[k])) != _show(k, body[DTO[k]])]
    if not diffs:
        return _refuse(f"已经是这样了：{target}：{before}。不提交，也不发令牌。", "给的值和现状一样。", "不需要改；要改别的项再说。")
    text = (f"申请口径「{target}」将改：\n  - 现在：{before}\n  - 改后：{after}\n"
            "口径不分版本，对所有日子生效；提交后不自动重算，已核算的日子还是按旧口径算的，要重算才变。")
    after_apply = f"已提交。「{target}」已按新口径保存；已核算的日子要重算才变，要不要重算、哪几个月，由 HR 决定（hrc_recalculate）。"
    structured = {"fieldChanges": diffs, "before": before, "after": after, "needsRecalculation": True, "afterApply": after_apply}
    return PreviewResult(text, structured, {"policyId": current["id"], "body": body})


async def execute(api, token, payload):
    return await api.update_request_policy(token, payload["policyId"], payload["body"])


register(ChangeKind("request_policy_update", PERMISSION, preview, execute,
                    "policy（「请假·事假」「事假」「外出」「出差」）, changes{duration_basis?（按排班工作日/按自然日）, unit?（按小时/按天）, minimum_minutes?, rounding_minutes?, "
                    "rounding_mode?（向上/四舍五入/向下）, deduct_lunch?, minimum_days?（按天时 0/0.5/1）, count_outside_shift?}", needs_periods=False))
