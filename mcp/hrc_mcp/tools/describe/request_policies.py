from ...backend import HrcApi
from ...labels import label, options
from ...text import four_parts
from .. import ToolOutcome

NOUN = "申请口径"
_LEAVE = {0, "Leave"}


def _row(p: dict) -> dict:
    is_leave = p.get("kind") in _LEAVE
    return {"kind": label("request_kind", p.get("kind")), "leaveType": label("leave_type", p["leaveType"]) if p.get("leaveType") is not None else None,
            "durationBasis": label("leave_duration_basis", p.get("durationBasis")) if is_leave else None,
            "minimumMinutes": p.get("minimumMinutes"), "roundingMinutes": p.get("roundingMinutes"),
            "roundingMode": label("rounding_mode", p.get("roundingMode")), "deductLunch": bool(p.get("deductLunch")),
            "unit": label("policy_unit", p.get("unit", 0)) if is_leave else None,
            "minimumDays": (p.get("minimumHalfDays") or 0) / 2, "countOutsideShift": bool(p.get("countOutsideShift"))}


def _rule(r: dict) -> str:
    leave = f"{r['durationBasis']}，" if r["durationBasis"] else ""
    # 按天计量时分钟起步与取整不生效，照列会让 HR 以为它们还管用
    if r["unit"] == "按天":
        days = r["minimumDays"]
        amount = ("按天计，起步 1 天（这天请了就按全天计）" if days >= 1
                  else "按天计，起步 0.5 天（碰到的半天按那个半天的实际班内时长整段计）" if days > 0 else "按天计，不起步（按实际时长计）")
    else:
        # 起步与步长填 0 就是不起步、不取整，不是「没读到」
        minimum = f"起步 {r['minimumMinutes']} 分钟" if r["minimumMinutes"] else "不设起步"
        rounding = f"按 {r['roundingMinutes']} 分钟{r['roundingMode']}取整" if r["roundingMinutes"] else "不取整"
        amount = f"{minimum}，{rounding}"
    # 不开时班外部分按上下班截掉，是默认口径，不必说
    outside = "，落在一天内的单在上班前、下班后的部分照单据计入" if r["countOutsideShift"] else ""
    return f"{leave}{amount}，{'扣午休' if r['deductLunch'] else '不扣午休'}{outside}"


def _lines(rows: list[dict]) -> list[str]:
    """口径完全相同的假别并成一行列出假别，外出、出差各自一行。"""
    leave: dict[str, list[str]] = {}
    lines: list[tuple[str, str]] = []
    for r in rows:
        rule = _rule(r)
        if r["leaveType"]:
            if rule not in leave:
                leave[rule] = []
                lines.append(("leave", rule))
            leave[rule].append(r["leaveType"])
        else:
            lines.append((r["kind"], rule))
    return [f"请假·{'、'.join(leave[rule])}：{rule}" if kind == "leave" else f"{kind}：{rule}" for kind, rule in lines]


def _without(rows: list[dict]) -> list[str]:
    have = {(r["kind"], r["leaveType"]) for r in rows}
    return [leave for leave in options("leave_type") if ("请假", leave) not in have] + [k for k in ("外出", "出差") if (k, None) not in have]


async def read(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    rows = [_row(p) for p in await api.list_request_policies(token)]
    missing = _without(rows)
    out = {"what": "request_policies", "items": rows, "withoutPolicy": missing}
    nxt = ("要改已有口径，告诉我改成什么，我用 hrc_preview_change（request_policy_update）先预览；新建、删除口径在【配置】→【申请口径】页。"
           "改完要重算才影响已算的日子（问过 HR 后用 hrc_recalculate 在对话里重算）。每一项的含义用 hrc_how_to 查申请口径。")
    if not rows:
        return ToolOutcome(four_parts("申请口径", "没有申请口径。", "一条都没配：所有请假、外出、出差都按原始时长计入，不起步、不取整、不扣午休，请假按排班工作日处理，核算时提示缺少假期口径配置。", nxt),
                           {**out, "outcome": "none"})
    basis = "\n".join(f"  - {l}" for l in _lines(rows))
    if missing:
        basis += f"\n没配口径的：{'、'.join(missing)}。没配口径的类型照样核算，按原始时长计入，不起步、不取整、不扣午休，请假按排班工作日处理，并在核算提示里记「缺少假期口径配置」。"
    return ToolOutcome(four_parts("申请口径", f"共 {len(rows)} 条口径。", basis, nxt), {**out, "outcome": "ok"})
