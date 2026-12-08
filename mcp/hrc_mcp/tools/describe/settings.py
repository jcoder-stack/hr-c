from ...backend import BackendError, HrcApi, Unauthorized
from ...config_text import hm
from ...tenant_settings import FIELDS, show
from ...text import four_parts
from .. import ToolOutcome

NOUN = "模块设置"
UNSET = "未设"
_RAW = ("defaultAttendanceGroupId", "periodStartDay", "scheduleHorizonMonths", "scheduleHorizonAutoRoll", "scheduleWindowToleranceHours",
        "standardWorkdayMinutes", "halfDaySplitTime", "makeupAcceptanceDays", "requestAcceptanceDays", "exemptHireDate",
        "hrRosterRootDepartment")


async def _group_name(api: HrcApi, token: str, group_id: str | None) -> str | None:
    """默认考勤组只是把 id 换成名字；组列表读不到（权限或后端出错）不该让整份设置读不出来。"""
    if not group_id:
        return None
    try:
        return next((g.get("name") for g in await api.list_groups(token) if g.get("id") == group_id), None)
    except Unauthorized:
        raise
    except BackendError:
        return None


# 设置页「设置或取消补卡的核算截止」要求一并提醒的：两条截止都在起作用
_MAKEUP_ALSO = "；考勤组的【补卡截止（小时）】也在起作用，两条都配时，异常的「可补 / 已过期」取较早的那个截止"


def _acceptance(days, what: str) -> str:
    if days is None:
        return f"{UNSET}（不设截止，{what}什么时候交都计入）"
    return f"周期结束后 {days} 天内由员工提交才计入核算（按提交时间，不看审批何时通过；超期的当作没有）"


def _lines(s: dict, default_name: str | None) -> list[tuple[str, str, bool]]:
    """（名称，说明，是否未设）。名称就是模块设置页上的字段名，说明照设置页的讲法，未设的含义也照它。"""
    if not s["defaultAttendanceGroupId"]:
        default = (f"{UNSET}（既没有手工分配、也没落进任何规则的在职员工当天没有排班、不核算，周期巡检会把这些人列为配置异常）", True)
    elif default_name:
        default = (f"「{default_name}」（既没有手工分配、也没落进任何规则的在职员工由它排班）", False)
    else:
        default = ("已指定一个考勤组，但读不到它的名字", False)
    root = (s["hrRosterRootDepartment"] or "").strip()
    unset = lambda v: v is None  # noqa: E731
    return [
        ("默认考勤组", default[0], default[1]),
        ("周期起始日", f"每月 {s['periodStartDay']} 号开始，到下个月这一天的前一天结束（已有周期不变，只影响之后新派生的周期）", unset(s["periodStartDay"])),
        ("标准工作日（分钟）", f"{s['standardWorkdayMinutes']} 分钟（自由打卡班的应出勤、按自然日计的假、月报分钟折天数都按它）", unset(s["standardWorkdayMinutes"])),
        ("半天分界时刻", f"{hm(s['halfDaySplitTime'])}（单段班用它切上午下午；多段固定班取段与段之间最大空档的中点）", unset(s["halfDaySplitTime"])),
        ("上月补卡的核算截止（次月前 N 天内提交才计入）", _acceptance(s["makeupAcceptanceDays"], "补卡") + _MAKEUP_ALSO, unset(s["makeupAcceptanceDays"])),
        ("上月请假、外出、出差的核算截止（次月前 N 天内提交才计入）", _acceptance(s["requestAcceptanceDays"], "请假、外出、出差"), unset(s["requestAcceptanceDays"])),
        ("排班地平线（月）", f"提前排到今天之后 {s['scheduleHorizonMonths']} 个月", unset(s["scheduleHorizonMonths"])),
        ("排班地平线自动滚动", {True: "开（每天给该有排班却没排到地平线的人补排班，只补缺口）", False: "关（不再每日自动补，排班只在手动生成、重算或配置变更触发重排时延伸）"}.get(s["scheduleHorizonAutoRoll"], UNSET),
         s["scheduleHorizonAutoRoll"] is None),
        ("打卡窗口容差（小时）", f"{s['scheduleWindowToleranceHours']} 小时（班次没配最早、最晚打卡时刻时，窗口取首段开始前到末段结束后各这么多小时；配了窗口的班次与自由打卡班不用它）", unset(s["scheduleWindowToleranceHours"])),
        ("花名册根部门", f"「{root}」（导入 HR 花名册时一级部门建在它下面）" if root else f"{UNSET}（一级部门就是顶层）", not root),
        ("入职日豁免", {True: "开（入职日与返聘日当天不判迟到、早退、缺卡、旷工，打卡与工时照常记）", False: "关（入职当天照常判定）"}.get(s["exemptHireDate"], UNSET),
         s["exemptHireDate"] is None),
    ]


async def read(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    raw = await api.get_settings(token) or {}
    s = {k: raw.get(k) for k in _RAW}
    default_name = await _group_name(api, token, s["defaultAttendanceGroupId"])
    # 上面这几项有更细的讲法；其余照界面分块逐项列出
    lines = _lines(s, default_name) + [(f"【{f.block}】{f.label}", show(f, raw.get(f.dto)), f.kind.endswith("?") and raw.get(f.dto) is None)
                                       for f in FIELDS if f.dto not in _RAW]
    unset = [name for name, _, is_unset in lines if is_unset]
    conclusion = f"共 {len(lines)} 项设置" + (f"，其中 {len(unset)} 项未设：{'；'.join(unset)}。" if unset else "，都有值。")
    basis = "\n".join(f"  - {name}：{text}" for name, text, _ in lines)
    nxt = ("要改哪项，告诉我改成什么，我用 hrc_preview_change（settings_update，键见结构化结果 fields[].key）先预览给 HR 看；也可以在【配置】→【模块设置】页改。"
           "某一项的含义用 hrc_how_to 查模块设置。")
    fields = [{"key": f.key, "label": f.label, "block": f.block, "value": show(f, raw.get(f.dto), default_name), "effect": f.effect} for f in FIELDS]
    return ToolOutcome(four_parts("模块设置（整个租户共用，不分考勤组）", conclusion, basis, nxt),
                       {"what": "settings", "outcome": "ok", "settings": {**s, "defaultAttendanceGroup": default_name}, "fields": fields})
