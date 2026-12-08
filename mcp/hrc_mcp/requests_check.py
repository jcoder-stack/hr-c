"""被申请口径折算、或时刻零碎的假勤的措辞。只显示后端给的原因，不自己再推规则，也不含任何口径数值。"""

from datetime import date

from .days import hours, minutes
from .labels import label

_UNEXPLAINED = "按现在的口径推不出原因（口径可能在核算后改过，重算后会更新）"

# RequestAdjustmentReason 的整数值，与后端枚举一致
ROUNDING, MINIMUM, MINIMUM_LIMITED, UNCONFIGURED, UNEXPLAINED, CONTIGUOUS_MINIMUM, FRAGMENTED_TIME, HALF_DAY, STATED_CHOSEN, OUTSIDE_SHIFT = 0, 1, 2, 3, 4, 5, 6, 7, 8, 9
_NAMES = {"Rounding": ROUNDING, "Minimum": MINIMUM, "MinimumLimited": MINIMUM_LIMITED, "Unconfigured": UNCONFIGURED, "Unexplained": UNEXPLAINED,
          "ContiguousMinimum": CONTIGUOUS_MINIMUM, "FragmentedTime": FRAGMENTED_TIME, "HalfDay": HALF_DAY, "StatedChosen": STATED_CHOSEN, "OutsideShift": OUTSIDE_SHIFT}

_FRAGMENTED_TAIL = "，按实际计入"


def reasons_of(adjustment: dict | None) -> list[int]:
    """原因统一成整数；后端按名字或数字序列化都认。没有原因的折算记为推不出原因。"""
    if adjustment is None:
        return []
    out = [_NAMES.get(r, r) for r in adjustment.get("reasons") or []]
    return out or [UNEXPLAINED]


def kind_text(applied: dict) -> str:
    """请假写假别，外出、出差写类型。"""
    if applied.get("kind") in (0, "Leave") and applied.get("leaveType") is not None:
        return label("leave_type", applied["leaveType"])
    return label("request_kind", applied.get("kind"))


def md(iso: str) -> str:
    d = date.fromisoformat(str(iso)[:10])
    return f"{d.month}/{d.day}"


def describe_adjustment(applied: dict, kind_label: str) -> str | None:
    """一天一张单被折算的原因；没被折算返回 None。"""
    adjustment = applied.get("adjustment")
    reasons = reasons_of(adjustment)
    if not reasons:
        return None
    parts = []
    for reason in reasons:
        if reason == ROUNDING:
            step, mode = adjustment.get("roundingMinutes"), adjustment.get("roundingMode")
            parts.append(f"按 {step} 分钟{label('rounding_mode', mode)}取整" if step and mode is not None else "按申请口径取整")
        elif reason == MINIMUM:
            start = adjustment.get("minimumMinutes")
            parts.append(f"{kind_label}起步 {minutes(start)}" if start else f"{kind_label}起步")
        elif reason == CONTIGUOUS_MINIMUM:
            # 几张相连的请假算一次，补足的分钟记在整串最早那张上，HR 要知道另几张单也在这一串里
            start, chain = adjustment.get("minimumMinutes"), adjustment.get("chainMinutes")
            added = (applied.get("effectiveMinutes") or 0) - (applied.get("rawMinutes") or 0)
            parts.append(f"与相连的请假合算一次{kind_label}起步" + (f" {minutes(start)}" if start else "")
                         + (f"（整串 {minutes(chain)}）" if chain else "") + f"，补的 {minutes(added)}记在这张")
        elif reason == FRAGMENTED_TIME:
            # 时刻只在核算过的日子上才有；缺时刻时去掉括号里的时刻，其余照旧
            start, end = adjustment.get("startLocal"), adjustment.get("endLocal")
            span = f"{start}–{end}，" if start and end else ""
            head = f"单据时刻零碎（{span}不在整点、半点或班次分界上）"
            # 「按实际计入」只在零碎是唯一原因时才对；并存起步等原因时分钟可能被改，不能这么说
            parts.append(head + _FRAGMENTED_TAIL if reasons == [FRAGMENTED_TIME] else head)
        elif reason == HALF_DAY:
            # 起步 1 天时这天整天计；否则是碰到的半天按那个半天的班段整段计
            parts.append(f"{kind_label}按天计、起步 1 天，这天按全天计入" if adjustment.get("minimumHalfDays") == 2
                         else f"{kind_label}按天计、起步 0.5 天，用到的半天按那个半天的班内时长整段计入")
        elif reason == STATED_CHOSEN:
            parts.append("HR 在假勤对比里确认以企微时长为准，按企微时长计入（封顶到当天没被占的班内时间）")
        elif reason == OUTSIDE_SHIFT:
            parts.append(f"班外 {minutes(adjustment.get('outsideShiftMinutes'))}照单据计入")
        elif reason == MINIMUM_LIMITED:
            parts.append(f"起步受当天空余时间限制，只计 {hours(applied.get('effectiveMinutes'))}")
        elif reason == UNCONFIGURED:
            parts.append("这类申请没有配置口径")
        else:
            parts.append(_UNEXPLAINED)
    return "，".join(parts)


def fragmented_only(adjustment: dict | None) -> bool:
    """时刻零碎是不是这一天这张单的唯一原因，此时分钟没有被改。"""
    return reasons_of(adjustment) == [FRAGMENTED_TIME]


def fragmented_only_line(effective: int, reason: str) -> str:
    """零碎是唯一原因时的整句：不说「系统按 X 计」，只说按实际计入。"""
    return f"{reason.removesuffix(_FRAGMENTED_TAIL)}，按实际 {hours(effective)} 计入"


def annotation(effective: int, raw: int, reason: str, when: str | None = None, only_fragmented: bool = False) -> str:
    """「单据班内时长」是扣掉被外出、出差、旧单占用之后落在班内的分钟，不是单据上写的时长。
    只有时刻零碎时分钟没有被改，不能说「系统按 X 计」，改说按实际计入；only_fragmented 由调用方按原因列表判定。"""
    if only_fragmented:
        return f"⚠ {fragmented_only_line(effective, reason)}" + (f"（{when}）" if when else "")
    return f"⚠ 系统按 {hours(effective)} 计：单据班内时长 {hours(raw)}，{reason}" + (f"（{when}）" if when else "")
