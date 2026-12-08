import asyncio
import json
import re
from collections import Counter, defaultdict
from datetime import date, timedelta

import httpx

from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..changes.resolve import ResolveError
from ..changes.resolve import employee as resolve_employee
from ..days import FLAGS, TENANT_TZ, _flag_names, _parse_utc, flags, review_state, weekday
from ..evidence import _minutes_of_day, ordered_segments, quartiles, rank_nearest, related_entries, shift_diff
from ..knowledge import KnowledgeBase
from ..labels import label, reverse
from ..periods import completeness_text, data_completeness, local_time
from ..requests_check import annotation, describe_adjustment, fragmented_only, kind_text
from ..text import four_parts
from . import ToolOutcome, ToolSpec
from .evidence_common import (BATCH_LIMIT, UNBOUND_LIMIT, WORKDAY, attempt, boundary_sides, boundary_text, clock_range_text, employment_spans, employment_text, group_text, in_latest_roster, last_punch,
                              last_punch_text, nothing, offset_range_text, previous_last_punch, related_text, roster_import, roster_text, same_name_unbound, who)
from .find_employee import _account

# 技术常量：文字依据里列出的天数，其余看结构化数据
_TEXT_ROWS = 10
# 不点名 sections 时给概览：客户端对单次工具结果有上限（Claude Code 超了只存盘让模型另读），结构化逐日最多给这么多天，技术常量
_OVERVIEW_DAYS = 10
# 技术常量：单次工具结果的字符预算（文字加结构化 JSON），逐日行放不下的截掉；余量留给截断说明里的数字
_RESULT_BUDGET = 25000
_BUDGET_SLACK = 200
_SECTIONS = ("days",)
_OVERVIEW_MARK = "（概览）"
_ISO_DATE = re.compile(r"^\d{4}-\d{2}-\d{2}$")
_DAY_MINUTES = 1440
# 技术取法：跨零点的班次从当天这个时刻收到次日这个时刻，把一个夜班的上下班卡放进同一天；不是业务口径
_OVERNIGHT_PIVOT = "12:00"
_WORKDAY_LABEL = label("day_kind", 0)
_ABSENT = next(zh for _, name, zh in FLAGS if name == "Absent")
_MANUAL = label("settlement_mode", 1)
_FREE = label("shift_type", 2)
_FLEX = label("shift_type", 1)
_WECOM = label("punch_source", 0)
_COVERING = (label("request_kind", 0), label("request_kind", 2))
_APPROVED = label("request_status", 0)
_REVIEW = {"corrected": label("review_kind", "Corrected"), "confirmed": label("review_kind", "Confirmed")}
_OVERRIDES = (0, 1, "EmployeeOverride", "GroupOverride")
_BLOCKS = {"assignments": "分配", "peers": "同部门分组", "silence": "最后打卡与账号", "related": "已知差异"}
_FIELDS = {"days.unattributedPunches": "全部打卡", "days.nearestShift": "最贴近的班次（班次列表）", "days.decidedBy": "排班来源", "days.makeupRequests": "补卡单据", "names": "考勤组名称",
           "silence.lastPunchDate": "前一周期的最后打卡日", "silence.sameNameUnbound": "同名未绑定账号", "silence.rosterImport": "花名册导入日期"}
# 班次列表没取到时分不出自由打卡的天，带着它们算偏移会把零点当成应到，宁可不算
_OFFSETS_SKIPPED = "profile.offsetFromExpected"
_NEXT = ("这是取证数据，不是结论；分析时每条结论须标推测，并附依据与核实办法，推测不能直接作为改动的理由。"
         "转述给 HR 时不念条目编号、不给置信度百分比，有与推测不符的事实（反证）要写明。"
         "对照哪些候选原因用 hrc_list_anomaly_causes；某天为什么这么判用 hrc_explain_day。"
         "数据齐备度有提示时，先告诉 HR 哪类数据没导全或数字可能过时，再分析其余异常。")
_NEXT_ALL_DAYS = "要看全部天，用 sections=[\"days\"] 再取一次。"
_RELATED_REPEATED = "已知差异同概览，这次不重复给"

# 由 server.build_app 注入；没装载时 related 一块写没取到
KNOWLEDGE: KnowledgeBase | None = None

DESCRIPTION = (
    "取证类：给某人某个周期的逐日客观数据，供分析配置或数据问题——每天的日类型、考勤组、班次、应到应走、归入这天的卡与这个自然日里不在本周期任何打卡窗口内的卡、异常与分钟、当天单据（含审批中与已驳回，带起止时刻或上下午与计入分钟）与被按口径折算的单据（单据班内时长、系统计入与原因）、"
    "排班来源、纠正 / 确认无误，以及与打卡最贴近的白天班次、跨夜窗口内更贴近的夜班和所排班次的时刻差；工作日首末卡分布、休息日有卡的日子与同周工作日旷工；周期内的分配段与来源、异常第一次出现的日期；"
    "同部门（不含下级）各组人数；入离职日在本周期时登记日期与首次 / 最后打卡日的相差天数、其间的异常天数与登记日期之外的卡；最后打卡日、花名册导入日期与是否在最近一次花名册里、账号绑定与同名未绑定账号；相关已知差异条目。"
    "只给数字与对比，不给原因；数据供分析，结论须标推测并附依据与核实办法。HR 明确要分析某人的异常（「看看这个人为什么老旷工，是不是配置问题」）时用它。不传 sections 给概览：只列值得看的天；要全部天点名 days。"
    "不要用它回答谁有异常（用 hrc_list_period_issues），也不要用它查某天为什么这么判（用 hrc_explain_day）；全公司的分布用 hrc_get_anomaly_landscape。"
)
INPUT_SCHEMA = {"type": "object", "properties": {
    "employee": {"type": "string", "description": "姓名或企微账号"},
    "period": {"type": "string", "description": "周期编码，如 2026-09"},
    "sections": {"type": "array", "items": {"type": "string", "enum": [*_SECTIONS]},
                 "description": "不传给概览：只列值得看的天；要全部天点名 days"},
    "date_from": {"type": "string", "description": "可选，YYYY-MM-DD，须在周期内；只限定列出的逐日行，汇总仍按全部天；不传从周期第一天起"},
    "date_to": {"type": "string", "description": "可选，YYYY-MM-DD，须在周期内且不早于 date_from；不传到周期最后一天"}},
    "required": ["employee", "period"]}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "employee": {"type": "object", "description": "employeeId、account（企微账号，没有时为 null）、name（姓名，取不到为 null）、accountBound、departments"}, "period": {"type": "string"}, "dateFrom": {"type": "string"}, "dateTo": {"type": "string"},
    "settlementMode": {"type": ["string", "null"], "description": "本周期汇总的核算方式"},
    "daysCalculated": {"type": "boolean", "description": "false 表示人工核算，系统不核算这个人的逐日结果，days 与 profile 为空不代表没出勤"},
    "days": {"type": "array", "items": {"type": "object"},
             "description": "不点名 sections 时只列值得看的天（有异常、有单据或被折算的单、别的班次比所排更贴近打卡、休息日有卡、有纠正或确认、有不在本周期任何窗口的卡），"
                            "最多几天：先挑旷工、休息日有卡、有单据被折算的天，再按日期补满，给出的行按日期排；"
                            "sections 点名 days 时给全部天；date_from / date_to 只限定这里列出的天。放不下单次结果预算时点名的只给前面的天、概览按上面的先后挑，没列全的写在 truncated。"
                            "值为 null、false 或空列表的键省略（unattributedPunches 例外：原始打卡没取到时为 null，取到了没有才省略），可能省略的键："
                            "group、groupSource、shift、plannedStart、plannedEnd、expectedStart、expectedEnd、punches、unattributedPunches、issues、requests、adjustedRequests、decidedBy、review、"
                            "scheduledShiftType、comparedAgainst、nearestShift、overnightMatch、scheduledShiftDiff、plannedDiff，卡与单据里为 null 或 false 的键同样省略。每天：kind、group、groupSource、shift、plannedStart、plannedEnd（班次名义起止，弹性班为区间起点与最晚该走）、"
                            "expectedStart、expectedEnd（当天应到应走，弹性班按到岗推算，区间内到岗即应到）、punches（归入这天的卡：at、source 来源、wecomMark 企微标记如管理员校准、voided、superseded）、"
                            "unattributedPunches（这个自然日里没归入本周期任何一天的卡：at 当天时刻、source 来源；原始打卡没取到为 null）、issues、分钟、"
                            "requests（各状态；时段只取结构化字段：granularity、按时刻的 startLocal / endLocal、按半天的 startPart / endPart 与这天覆盖的 dayStartLocal / dayEndLocal、"
                            "effectiveMinutes 为当天核算采用的分钟，未采用为 null；补卡另带 slot、punchTime）、"
                            "adjustedRequests（当天已通过、被按口径折算或时刻零碎的单：kind、rawMinutes 单据班内时长、effectiveMinutes 系统计入、reason 后端给的折算原因、"
                            "fragmentedOnly 为 true 时只是时刻零碎、分钟没改）、decidedBy、review、"
                            "scheduledShiftType（所排班次类型）、comparedAgainst（所排一侧的基准：shift 按所排班次定义，planned 按当天应到应走——弹性班没有固定班段时用；"
                            "null 不比：休息日、没排应到应走的天、自由打卡，这些天 nearestShift、overnightMatch、scheduledShiftDiff 也都是 null）、scheduledShiftDiff（所排一侧首末卡的时刻差；所排班次按它自己的窗口收卡：不跨零点取当天自然日的卡，跨零点取当天 12:00 到次日 12:00 的卡，技术取法）、"
                            "nearestShift（不跨零点的白天班次按定义、取当天自然日的首末卡比；shift 基准时给最贴近的班次，可能就是所排班次；planned 基准时只在有班次严格更贴近时给，否则 null；"
                            "别的班次严格更贴近时，并列的 tiedShifts 列出全部并列班次及同部门（不含下级）周期内用过它的人数，所排班次在前，其次同部门用得多的在前）、"
                            "overnightMatch（只在所排班次不跨零点时给：跨零点的夜班在当天 12:00 到次日 12:00 的窗口里比，严格比所排一侧更贴近才给 shiftName、diffMinutes，"
                            "几个夜班并列时 tiedShifts 同 nearestShift 列出全部并列班次，否则 null。"
                            "只看打卡时刻分不清下班晚和上夜班：这个窗口会把当天晚走的卡和次日早到的卡配成一对）、"
                            "plannedDiff（首末卡与当天应到应走 expectedStart / expectedEnd 的时刻差；自由打卡为 null）。比较与归入哪一天无关"},
    "daysOmitted": {"type": ["object", "null"], "description": "概览省略的不值得看的天（date_from / date_to 范围内）：count 天数、kinds（日类型 → 天数）；点名全部天或人工核算时为 null"},
    "detail": {"type": "boolean", "description": "true 为点名了 days 的全部天，false 为概览"},
    "truncated": {"type": "object", "description": "没列全的块及另有的行数（days：该列而没放进结构化 days 的天数，概览行数上限或单次结果预算所致）；点名 sections=[\"days\"] 并用 date_from 从没给的第一天接着取，文字里写明是哪天"},
    "profile": {"type": "object", "description": "工作日首末卡时刻与相对应到应走的分位数（取后端归入这天的有效卡，作废与被取代的不算，夜班次日凌晨的下班卡算上班那天，不是 days 比较用的窗口；末卡可以在次日，落在次日的时刻写成「次日 HH:MM」，偏移按日期算；只取有首末两次卡的天；偏移 offsetFromExpected 相对当天应到应走，弹性班按到岗推算；自由打卡的天不计偏移与所排时刻；offsetNote 写明这两类；班次列表没取到时分不出自由打卡的天，偏移为 null）、所排应到应走、休息日有卡的日子、"
                                                "同周休息日有卡且工作日旷工的周、shiftComparison（参与比较的工作日数 comparedDays、其中按当天应到应走比的 plannedBaselineDays、"
                                                "白天班次比所排班次更贴近打卡的日期 nearerShiftDates、跨夜窗口内夜班更贴近的日期 overnightNearerDates、没有可比一侧而不比的天数 notComparedDays）"},
    "assignments": {"type": ["array", "null"], "description": "与周期重叠的分配段：group、source、effectiveDate、expiryDate"},
    "firstIssueDate": {"type": ["string", "null"]},
    "peers": {"type": ["object", "null"], "description": "同部门（不含下级）每人周期内出现最多的组：groups（组名 → 人数；组名没取到时用组 Id）、own（此人自己的组，同样规则；此人在这些部门里没有已核算的天为 null）"},
    "silence": {"type": ["object", "null"], "description": "employment（与周期重叠的任职段：hireDate、leaveDate，leaveDate 为 null 即没登记离职；没取到为 null）、lastPunchDate、lastPunchFrom（period / previous / no_previous / none / unavailable；人工核算不取为 skipped）、"
                                                       "rosterImport、inLatestRoster（最近一次花名册导入那天在不在职：花名册是完整名单、不在册的人按离职处理，所以那天在职即在那份花名册里；"
                                                       "true 在、false 不在，花名册导入日期没取到或没导入过花名册时为 null）、accountBound、sameNameUnbound"},
    "boundary": {"type": ["array", "null"], "items": {"type": "object"},
                 "description": "登记的入职日或离职日落在已核算范围内时一侧一项：side（hire / leave）、registeredDate、punchDate（任职段内首次 / 最后打卡日，没有卡为 null）、"
                                "gapFrom、gapTo、gapDays（入职日到首次打卡前一天、最后打卡次日到离职日的自然日数，没有相差为 0）、issueDaysInGap、"
                                "coveredDaysInGap（其中有已通过的请假 / 出差的天）、punchDatesOutside（本周期内登记入职日之前、离职日之后有卡的日子；原始打卡没取到为 null）；"
                                "只摆日期与天数，不设门槛；人工核算或任职记录没取到为 null"},
    "related": {"type": ["array", "null"], "description": "周期内出现过的异常类型相关的已知差异条目，只作参考，不表示适用于哪一天；每条 id、category（A 规则配置 / B 设计口径 / C 代码缺陷 / 企微 / 数据）、status、authority（ours 以我们为准 / wecom 以企微为准、要我们改 / data 先补数据）、direction（谁偏高偏低）、metric（对应的指标）、claim、ours；带日期的条目只在日期落在本周期时给，已修复的代码缺陷不给；点名 days 或给了 date_from / date_to 时为 null（同概览，不重复给）"},
    "dataCompleteness": {"type": ["object", "null"], "description": "周期的数据齐备度（全公司的，不是此人的），与 hrc_get_period_status 同一口径：stale（数字可能已过时，已封账为 false）、staleReasons、"
                                                                   "importCoverage（每种导入一行：kind、coverage 覆盖区间或没导过、hints 因账号未关联跳过的行数）、started（周期已开始）、"
                                                                   "inProgress（已开始未结束：数据本来只到今天，没覆盖到周期末不算没导全）；周期视图没取到为 null"},
    "unavailable": {"type": "object", "description": "没取到的块（或 块.字段）及原因"}}}


def _workday(day: dict) -> bool:
    return day.get("kind") in WORKDAY


def _valid_punches(day: dict) -> list[str]:
    return sorted(p["atLocal"] for p in day.get("punches") or [] if p.get("atLocal") and not p.get("voided") and not p.get("superseded"))


def _hm(local: str) -> str:
    return local[11:16]


def _planned(day: dict) -> tuple[str | None, str | None]:
    segs = sorted(day.get("segments") or [], key=lambda s: s.get("index", 0))
    if not segs or not segs[0].get("plannedStartLocal") or not segs[-1].get("plannedEndLocal"):
        return None, None
    return _hm(segs[0]["plannedStartLocal"]), _hm(segs[-1]["plannedEndLocal"])


def _expected(day: dict) -> tuple[str | None, str | None]:
    """当天应到应走：固定班同班次时刻，弹性班按到岗推算（区间内到岗即应到）。"""
    segs = sorted(day.get("segments") or [], key=lambda s: s.get("index", 0))
    if not segs or not segs[0].get("expectedStartLocal") or not segs[-1].get("expectedEndLocal"):
        return None, None
    return _hm(segs[0]["expectedStartLocal"]), _hm(segs[-1]["expectedEndLocal"])


def _overnight_shift(shift: dict) -> bool:
    """班次定义里任何时刻带天数（「1.08:00:00」）或末段终点不晚于首段起点，就是跨零点的班。"""
    segs = ordered_segments(shift)
    if not segs:
        return False
    if any(re.match(r"^\d+\.", str(seg.get(k) or "")) for seg in segs for k in ("start", "end")):
        return True
    return _minutes_of_day(segs[-1]["end"]) <= _minutes_of_day(segs[0]["start"])


def _overnight_day(day: dict, shift_type: str | None) -> bool:
    """当天所排的应走时刻落在次日就是跨零点；自由打卡的应走是次日零点，但它没有上下班之分，按自然日收卡。"""
    segs = sorted(day.get("segments") or [], key=lambda s: s.get("index", 0))
    return shift_type != _FREE and bool(segs) and str(segs[-1].get("plannedEndLocal") or "")[:10] > day["date"][:10]


def _source(p: dict) -> str | None:
    return None if p.get("source") is None else label("punch_source", p["source"])


def _natural_punches(raw: list[dict], days: list[dict]) -> dict[str, list[dict]]:
    """全部原始打卡按自然日分组（租户本地时刻），标出是否归入了逐日视图里的某一天；作废或被校准取代的卡留在列表里但不参与比较。"""
    owner = {p.get("id"): d["date"][:10] for d in days for p in d.get("punches") or [] if p.get("id")}
    excluded = {p.get("id") for d in days for p in d.get("punches") or [] if p.get("voided") or p.get("superseded")}
    by_date: dict[str, list[dict]] = defaultdict(list)
    for i, p in enumerate(raw):
        at = _parse_utc(p["punchTimeUtc"]).astimezone(TENANT_TZ).strftime("%Y-%m-%dT%H:%M")
        by_date[at[:10]].append({"at": at, "key": p.get("id") or f"raw{i}", "day": owner.get(p.get("id")), "source": _source(p),
                                 "attributed": p.get("id") in owner, "excluded": p.get("id") in excluded})
    for rows in by_date.values():
        rows.sort(key=lambda r: r["at"])
    return by_date


def _attributed_by_date(days: list[dict]) -> dict[str, list[dict]]:
    """原始打卡没取到时只能用归入各天的卡，按卡自己的自然日分组。"""
    by_date: dict[str, list[dict]] = defaultdict(list)
    for d in days:
        for i, p in enumerate(d.get("punches") or []):
            if p.get("atLocal"):
                at = p["atLocal"][:16]
                by_date[at[:10]].append({"at": at, "key": p.get("id") or f"{d['date'][:10]}-{i}", "day": d["date"][:10], "source": _source(p),
                                         "attributed": True, "excluded": bool(p.get("voided") or p.get("superseded"))})
    for rows in by_date.values():
        rows.sort(key=lambda r: r["at"])
    return by_date


def _window(natural: dict[str, list[dict]], d: str, overnight: bool) -> list[dict]:
    """某个班次在 d 这天会收进来的有效卡：不跨零点取自然日，跨零点取 d 的 12:00 到次日 12:00。"""
    if not overnight:
        picked = natural.get(d, [])
    else:
        nxt = (date.fromisoformat(d) + timedelta(days=1)).isoformat()
        picked = [p for p in natural.get(d, []) if p["at"][11:] >= _OVERNIGHT_PIVOT] + [p for p in natural.get(nxt, []) if p["at"][11:] < _OVERNIGHT_PIVOT]
    return [p for p in picked if not p["excluded"]]


def _diffs(natural: dict[str, list[dict]], d: str, shifts: list[dict], overnight: bool) -> list[tuple[str, int]]:
    """同一类窗口里的班次（白天班次取自然日，夜班取跨夜窗口）各自与窗口首末卡的时刻差。"""
    pts = [p["at"] for p in _window(natural, d, overnight)]
    if len(pts) < 2:
        return []
    return [(s.get("name"), diff) for s in shifts if (diff := shift_diff(_hm(pts[0]), _hm(pts[-1]), s)) is not None]


def _closer(found: dict | None, diff: int) -> dict | None:
    return found if found is not None and found["diffMinutes"] < diff else None


def _peer_shift_use(facts: list[dict] | None, employee_id: str, shifts: list[dict] | None) -> dict[str, int] | None:
    """同部门（不含下级、不含本人）周期内工作日用过每个班次的人数。"""
    if facts is None or shifts is None:
        return None
    names = {s.get("id"): s.get("name") for s in shifts}
    people: dict[str, set] = defaultdict(set)
    for r in facts:
        if r.get("employeeId") != employee_id and r.get("shiftId") in names and r.get("kind") in WORKDAY:
            people[names[r["shiftId"]]].add(r.get("employeeId"))
    return {n: len(p) for n, p in people.items()}


def _local(text: str | None, chars: slice) -> str | None:
    # *Local 字段结尾常多拼一个 Z，其实已是租户本地时刻，只取子串，不转时区
    return None if not text else text[:16].replace("T", " ")[chars]


def _request_row(r: dict) -> dict:
    """单据的时段只取结构化字段：按时刻的单给起止，按半天的给上下午与这天覆盖的班上时段；计入分钟是当天核算采用的分钟，未采用为 null。"""
    def part(k):
        return None if r.get(k) is None else label("day_part", r[k])
    return {"kind": label("request_kind", r.get("kind")), "leaveType": None if r.get("leaveType") is None else label("leave_type", r["leaveType"]),
            "status": label("request_status", r.get("status")), "dateFrom": str(r.get("dateFrom") or "")[:10],
            "dateTo": str(r.get("dateTo") or "")[:10], "statedText": r.get("statedText"),
            "granularity": None if r.get("granularity") is None else label("granularity", r["granularity"]),
            "startLocal": _local(r.get("startLocal"), slice(None)), "endLocal": _local(r.get("endLocal"), slice(None)),
            "startPart": part("startPart"), "endPart": part("endPart"),
            "dayStartLocal": _local(r.get("dayStartLocal"), slice(11, None)), "dayEndLocal": _local(r.get("dayEndLocal"), slice(11, None)),
            "effectiveMinutes": r.get("effectiveMinutes")}


def _adjusted_rows(day: dict) -> list[dict]:
    """当天被折算或时刻零碎的已通过单：原本分钟、采用分钟与原因只取后端给的 adjustment，不自己判定。"""
    rows = []
    for a in day.get("appliedRequests") or []:
        reason = describe_adjustment(a, kind_text(a))
        if reason:
            rows.append({"kind": kind_text(a), "rawMinutes": a.get("rawMinutes") or 0, "effectiveMinutes": a.get("effectiveMinutes") or 0,
                         "reason": reason, "fragmentedOnly": fragmented_only(a.get("adjustment"))})
    return rows


def _makeup_row(r: dict) -> dict:
    d = str(r.get("date") or "")[:10]
    return {"kind": "补卡", "leaveType": None, "status": label("request_status", r.get("status")), "dateFrom": d, "dateTo": d,
            "statedText": None, "slot": r.get("slotText"), "punchTime": local_time(r.get("punchTimeUtc"))[-5:] or None}


def _day_row(day: dict, shifts: list[dict] | None, decided: dict | None, makeups: list[dict], natural: dict[str, list[dict]],
             calendar: bool, peer_use: dict[str, int] | None) -> tuple[dict, list[dict]]:
    """返回这天的行与所排一侧窗口收进来的有效卡（首末卡分布用）。"""
    d = day["date"][:10]
    start, end = _planned(day)
    exp_start, exp_end = _expected(day)
    scheduled = None if shifts is None else next((s for s in shifts if s.get("name") == day.get("shiftName")), None)
    shift_type = None if scheduled is None else label("shift_type", scheduled.get("type"))
    overnight_day = _overnight_day(day, shift_type)
    own_entries = _window(natural, d, overnight_day)
    own = [p["at"] for p in own_entries]
    nearest = night = diff = planned_diff = against = None
    # 休息日没有所排班次可比，没排应到应走的工作日也一样
    comparable = day.get("kind") in WORKDAY and bool(start and end)
    if len(own) >= 2:
        first, last = _hm(own[0]), _hm(own[-1])
        # 时刻差一律按 24 小时环算；自由打卡当天的应到应走是零点到次日零点，不是到岗离岗时刻
        planned_diff = shift_diff(first, last, {"segments": [{"start": exp_start, "end": exp_end}]}) if exp_start and exp_end and shift_type != _FREE else None
        own_diff = None if scheduled is None or not comparable else shift_diff(first, last, scheduled)
        if own_diff is not None:
            # 所排班次有固定班段：两边都按班次定义比，时刻差并列时算它最贴近
            diff, against = own_diff, "shift"
        elif comparable and scheduled is not None and planned_diff is not None:
            # 弹性班没有固定班段，所排一侧只能用当天应到应走；候选班次严格更近才给
            diff, against = planned_diff, "planned"
    if diff is not None:
        day_shifts = [s for s in shifts if not _overnight_shift(s)]
        candidates = _diffs(natural, d, day_shifts, False)
        if against == "shift":
            # 所排班次按它自己的窗口算，与白天班次同场比，并列时算它最贴近
            nearest = rank_nearest([(scheduled.get("name"), diff), *candidates], scheduled.get("name"), peer_use)
        else:
            nearest = _closer(rank_nearest(candidates, None, peer_use), diff)
        if nearest is not None and not nearest["diffMinutes"] < diff:
            nearest.pop("tiedShifts", None)
        if not overnight_day:
            # 只看打卡分不清下班晚和上夜班，夜班在跨夜窗口里另比、单列，不与白天班次混排
            night = _closer(rank_nearest(_diffs(natural, d, [s for s in shifts if _overnight_shift(s)], True), None, peer_use), diff)
    requests = [_request_row(r) for r in day.get("requestDetails") or []]
    # 逐日视图里的单据不含补卡；补卡单另取，审批中与已驳回的也要看到
    requests += [_makeup_row(r) for r in makeups]
    source = day.get("assignedSource")
    row = {"date": d, "kind": label("day_kind", day.get("kind")), "group": day.get("assignedGroupName"),
            "groupSource": None if source is None else label("assignment_source", source), "shift": day.get("shiftName"),
            "plannedStart": start, "plannedEnd": end, "expectedStart": exp_start, "expectedEnd": exp_end,
            "punches": [{"at": p["atLocal"][:16].replace("T", " "), "source": _source(p), "wecomMark": None if p.get("weComMark") is None else label("wecom_mark", p["weComMark"]) or None,
                         "voided": bool(p.get("voided")), "superseded": bool(p.get("superseded"))}
                        for p in sorted(day.get("punches") or [], key=lambda p: p.get("atLocal") or "")],
            "unattributedPunches": [{"at": p["at"][11:], "source": p["source"]} for p in natural.get(d, []) if not p["attributed"]] if calendar else None,
            "issues": flags(day.get("issueFlags")), "lateMinutes": day.get("lateMinutes") or 0,
            "earlyLeaveMinutes": day.get("earlyLeaveMinutes") or 0, "absentMinutes": day.get("absentMinutes") or 0,
            "requests": requests, "adjustedRequests": _adjusted_rows(day), "decidedBy": None if decided is None else decided.get(day["date"][:10]),
            "review": _REVIEW.get(review_state(day)), "scheduledShiftType": shift_type, "comparedAgainst": against,
            "nearestShift": nearest, "overnightMatch": night, "scheduledShiftDiff": diff, "plannedDiff": planned_diff}
    return row, own_entries


def _since_midnight(local: str, day: str) -> int:
    """local 距 day 当天零点的分钟数；归入这天的卡可能落在次日凌晨，按日期算而不是折进 24 小时。"""
    return (date.fromisoformat(local[:10]) - date.fromisoformat(day)).days * _DAY_MINUTES + _minutes_of_day(_hm(local))


def _expected_span(day: dict) -> tuple[str | None, str | None]:
    """当天应到应走的完整本地时刻（应走可能在次日）。"""
    segs = sorted(day.get("segments") or [], key=lambda s: s.get("index", 0))
    if not segs or not segs[0].get("expectedStartLocal") or not segs[-1].get("expectedEndLocal"):
        return None, None
    return segs[0]["expectedStartLocal"], segs[-1]["expectedEndLocal"]


def _clock(value: float) -> str:
    """距当天零点的分钟数写成钟点；落在次日的写「次日 HH:MM」，免得夜里的末卡读成当天凌晨。"""
    m = round(value)
    return ("次日 " if m >= _DAY_MINUTES else "") + f"{m // 60 % 24:02d}:{m % 60:02d}"


def _clock_quartiles(values: list[int]) -> dict | None:
    q = quartiles(values)
    if q is None:
        return None
    return {**{k: _clock(q[k]) for k in ("median", "q1", "q3")}, "n": q["n"]}


def _profile(days: list[dict], free_dates: set[str], flex_dates: set[str], offsets: bool) -> dict:
    """工作日首末卡取后端归入这天的有效卡（作废与被取代的不算），夜班次日凌晨的下班卡算上班那天；时刻与偏移按日期算，末卡可以在次日。"""
    firsts, lasts, first_off, last_off = [], [], [], []
    starts, ends = Counter(), Counter()
    rest_punch: list[str] = []
    weeks: dict[str, dict[str, list[str]]] = defaultdict(lambda: {"restDayPunchDates": [], "workdayAbsentDates": []})
    for day in days:
        d, punches = day["date"][:10], _valid_punches(day)
        week = (date.fromisoformat(d) - timedelta(days=date.fromisoformat(d).weekday())).isoformat()
        if not _workday(day):
            if punches:
                rest_punch.append(d)
                weeks[week]["restDayPunchDates"].append(d)
            continue
        if "Absent" in _flag_names(day.get("issueFlags")):
            weeks[week]["workdayAbsentDates"].append(d)
        start, end = (None, None) if d in free_dates else _planned(day)
        exp_start, exp_end = (None, None) if d in free_dates else _expected_span(day)
        if start:
            starts[start] += 1
            ends[end] += 1
        # 只有一次卡的天分不清是上班卡还是下班卡，进分布会把两头搅在一起
        if len(punches) >= 2:
            first, last = _since_midnight(punches[0], d), _since_midnight(punches[-1], d)
            firsts.append(first)
            lasts.append(last)
            if exp_start:
                first_off.append(first - _since_midnight(exp_start, d))
            if exp_end:
                last_off.append(last - _since_midnight(exp_end, d))
    paired = [{"weekStart": w, **v} for w, v in sorted(weeks.items()) if v["restDayPunchDates"] and v["workdayAbsentDates"]]
    notes = ([f"自由打卡没有固定应到应走，{len(free_dates)} 天不计所排时刻与偏移"] if free_dates else []) + (
        [f"弹性班按当天应到（区间内到岗即应到）算，{len(flex_dates)} 天"] if flex_dates else [])
    return {"firstPunch": {"clock": _clock_quartiles(firsts), "offsetFromExpected": quartiles(first_off) if offsets else None},
            "lastPunch": {"clock": _clock_quartiles(lasts), "offsetFromExpected": quartiles(last_off) if offsets else None},
            "plannedStarts": dict(starts), "plannedEnds": dict(ends),
            "offsetNote": "；".join(notes) or None,
            "restDayPunchDates": rest_punch, "pairedWeeks": paired}


def _assignments(rows: list[dict], date_from: str, date_to: str, names: dict | None) -> list[dict]:
    def overlaps(a: dict) -> bool:
        expiry = str(a.get("expiryDate") or "")[:10]
        return str(a.get("effectiveDate"))[:10] <= date_to and (not expiry or expiry >= date_from)
    picked = sorted(filter(overlaps, rows), key=lambda a: str(a.get("effectiveDate")))
    return [{"group": None if names is None else names.get(a.get("attendanceGroupId")), "source": label("assignment_source", a.get("source")),
             "effectiveDate": str(a.get("effectiveDate"))[:10], "expiryDate": str(a.get("expiryDate"))[:10] if a.get("expiryDate") else None}
            for a in picked]


async def _department_facts(api: HrcApi, token: str, code: str, dept_ids: list[str]) -> list[dict]:
    # 同部门只比本部门的人，下级部门不算进来
    results = await asyncio.gather(*(api.day_facts(token, code, department_id=d, include_sub=False) for d in dept_ids))
    return [r for rows in results for r in rows]


def _peers(facts: list[dict], employee_id: str, departments: list[str], names: dict | None) -> tuple[dict, str]:
    """返回结构化数据与文字。组名没取到时结构化数据留组 Id 供对照，文字写「组名没取到」，不给 HR 看 Id。"""
    by_emp: dict[str, Counter] = defaultdict(Counter)
    for r in facts:
        if r.get("attendanceGroupId"):
            by_emp[r.get("employeeId")][r["attendanceGroupId"]] += 1
    main = {eid: c.most_common(1)[0][0] for eid, c in by_emp.items()}
    groups = Counter(main.values()).most_common()
    own = main.get(employee_id)

    def key(gid):
        return (names or {}).get(gid) or gid
    if own is None:
        own_text = "此人在这些部门里没有已核算的天"
    elif (names or {}).get(own):
        own_text = f"此人在 {names[own]}"
    else:
        own_text = f"此人所在的组 {dict(groups)[own]} 人（组名没取到）"
    text = f"同部门（不含下级）{len(main)} 人：{'、'.join(f'{group_text(g, names)} {n} 人' for g, n in groups)}；{own_text}"
    return {"departments": departments, "people": len(main), "groups": {key(g): n for g, n in groups},
            "own": None if own is None else key(own)}, text


async def _schedules(api: HrcApi, token: str, employee_id: str, date_from: str, date_to: str) -> dict:
    rows = await api.list_schedules(token, employee_id, date_from, date_to)
    return {str(r.get("date"))[:10]: label("schedule_decided_by", r.get("decidedBy")) for r in rows if r.get("decidedBy") is not None}


def _marks(p: dict) -> str:
    """正常的企微卡不标；补卡、补录、管理员校准、作废、被校准取代的卡标出来。"""
    marks = [m for m in (None if p["source"] == _WECOM else p["source"], p.get("wecomMark"),
                         "作废" if p.get("voided") else None, "被校准取代" if p.get("superseded") else None) if m]
    return f"（{'、'.join(marks)}）" if marks else ""


def _punch_text(day: dict) -> str:
    def one(p):
        prefix = "次日 " if p["at"][:10] > day["date"] else ""
        return f"{prefix}{p['at'][11:]}{_marks(p)}"
    return "、".join(map(one, day["punches"])) or "无卡"


def _request_text(r: dict) -> str:
    if r["kind"] == "补卡":
        return " ".join(x for x in ("补卡", r["status"], r["slot"], r["punchTime"]) if x)
    head = f"{r['kind']}{'（' + r['leaveType'] + '）' if r['leaveType'] else ''} {r['status']}"
    dates = r["dateFrom"][5:] if r["dateFrom"] == r["dateTo"] else f"{r['dateFrom']}–{r['dateTo']}"
    times = None
    if r["startLocal"] and r["endLocal"]:
        same = r["startLocal"][:10] == r["endLocal"][:10]
        times = f"{r['startLocal'][11:]}–{r['endLocal'][11:]}" if same else f"{r['startLocal'][5:]}–{r['endLocal'][5:]}"
    elif r["startPart"]:
        parts = r["startPart"] if r["startPart"] == r["endPart"] else f"{r['startPart']}–{r['endPart']}"
        times = parts + (f" {r['dayStartLocal']}–{r['dayEndLocal']}" if r["dayStartLocal"] and r["dayEndLocal"] else "")
    counted = f"计入 {r['effectiveMinutes']} 分" if r["effectiveMinutes"] is not None else None
    return " ".join(x for x in (head, dates, times, counted) if x)


def _names(m: dict) -> str:
    return "、".join(t["shiftName"] for t in m["tiedShifts"]) if m.get("tiedShifts") else m["shiftName"]


def _tied(m: dict) -> str:
    return "并列，" if m.get("tiedShifts") else ""


def _day_rest(d: dict) -> str:
    """一天的文字去掉日期、星期与日类型之后的部分；这部分相同的相邻天在文字里并成一行。"""
    bits = [f"{d['group'] or '无考勤组'} · {d['shift'] or '无班次'}"]
    if d["expectedStart"]:
        nominal = f"（班次 {d['plannedStart']}–{d['plannedEnd']}）" if (d["plannedStart"], d["plannedEnd"]) != (d["expectedStart"], d["expectedEnd"]) else ""
        bits.append(f"应到应走 {d['expectedStart']}–{d['expectedEnd']}{nominal}")
    elif d["plannedStart"]:
        bits.append(f"应到应走 {d['plannedStart']}–{d['plannedEnd']}")
    bits.append(f"打卡 {_punch_text(d)}")
    if d["unattributedPunches"]:
        bits.append("本周期内不在任何打卡窗口的卡 " + "、".join(p["at"] + _marks(p) for p in d["unattributedPunches"]))
    if d["issues"]:
        spent = [f"{zh} {d[k]} 分" for zh, k in (("迟到", "lateMinutes"), ("早退", "earlyLeaveMinutes"), ("旷工", "absentMinutes")) if d[k]]
        bits.append("、".join(d["issues"]) + (f"（{'、'.join(spent)}）" if spent else ""))
    bits += [_request_text(r) for r in d["requests"]]
    bits += [annotation(a["effectiveMinutes"], a["rawMinutes"], a["reason"], only_fragmented=a["fragmentedOnly"]).removeprefix("⚠ ") for a in d["adjustedRequests"]]
    if d["decidedBy"] and d["decidedBy"] in {label("schedule_decided_by", k) for k in _OVERRIDES}:
        bits.append(d["decidedBy"])
    if d["review"]:
        bits.append(d["review"])
    # 弹性班没有固定班段，所排一侧比的是当天应到应走，不能说成「所排班次差」
    own = f"{'按当天应到应走' if d['comparedAgainst'] == 'planned' else '所排班次'}差 {d['scheduledShiftDiff']} 分"
    if _nearer_shift(d):
        ns = d["nearestShift"]
        bits.append(f"最贴近 {_names(ns)}（{_tied(ns)}差 {ns['diffMinutes']} 分，{own}）")
    if _overnight_nearer(d):
        om = d["overnightMatch"]
        bits.append(f"跨夜窗口内 {_names(om)} 更贴近（{_tied(om)}差 {om['diffMinutes']} 分，{own}）")
    return " · ".join(bits)


def _day_lines(rows: list[dict], in_range: list[dict], limit: int) -> tuple[list[str], int]:
    """文字依据的逐日行：除日期外写出来完全相同的相邻天并成一行。中间隔着同日类型、没列出的天（如正常上班的工作日）就断开，
    免得一行的日期区间盖住没列出的天；隔着别的日类型（如休息日）照样并，行里写明是几天。返回最多 limit 行与这些行含的天数。"""
    position = {r["date"]: i for i, r in enumerate(in_range)}
    runs: list[list[dict]] = []
    for r in rows:
        last = runs[-1][-1] if runs else None
        between = in_range[position[last["date"]] + 1:position[r["date"]]] if last else []
        if last and last["kind"] == r["kind"] and _day_rest(last) == _day_rest(r) and not any(b["kind"] == r["kind"] for b in between):
            runs[-1].append(r)
        else:
            runs.append([r])
    runs = runs[:limit]

    def line(run: list[dict]) -> str:
        first, last = run[0], run[-1]
        if len(run) == 1:
            return f"  - {first['date'][5:]} {weekday(first['date'])} {first['kind']} · {_day_rest(first)}"
        return f"  - {first['date'][5:]}–{last['date'][5:]} {first['kind']} {len(run)} 天：{_day_rest(first)}"
    return [line(run) for run in runs], sum(map(len, runs))


def _compared(d: dict) -> bool:
    return d["comparedAgainst"] is not None


def _nearer_shift(d: dict) -> bool:
    # 按时刻差比，不按班次名：同时刻的别名班次、所排班次本身最贴近，都不算不同
    return _compared(d) and d["nearestShift"] is not None and d["nearestShift"]["diffMinutes"] < d["scheduledShiftDiff"]


def _overnight_nearer(d: dict) -> bool:
    return _compared(d) and d["overnightMatch"] is not None


def _uncomparable(d: dict, paired: set[str]) -> bool:
    """排了班、所排一侧窗口里有首末卡，但所排班次没有可比的一侧（自由打卡）的工作日。"""
    return (d["kind"] == _WORKDAY_LABEL and bool(d["plannedStart"]) and d["date"] in paired and d["scheduledShiftType"] is not None
            and d["comparedAgainst"] is None)


def _shift_comparison(rows: list[dict], paired: set[str]) -> dict:
    return {"comparedDays": sum(map(_compared, rows)), "plannedBaselineDays": sum(_compared(r) and r["comparedAgainst"] == "planned" for r in rows),
            "nearerShiftDates": [r["date"] for r in rows if _nearer_shift(r)], "overnightNearerDates": [r["date"] for r in rows if _overnight_nearer(r)],
            "notComparedDays": sum(_uncomparable(r, paired) for r in rows)}


def _notable(d: dict) -> bool:
    """值得看的天：文字依据的逐日列表与结构化概览共用这一个判定。"""
    rest_punch = d["kind"] != _WORKDAY_LABEL and d["punches"]
    return bool(d["issues"] or d["requests"] or d["adjustedRequests"] or d["review"] or _nearer_shift(d) or _overnight_nearer(d) or rest_punch or d["unattributedPunches"])


def _more_days(rest: list[str], given: set[str]) -> str:
    """没放进结构化的天怎么接着取：点名全部天并从没给的第一天起；没给的天之后还有已给的天时说清会再给一遍。"""
    first, last = min(rest), max(rest)
    span = first[5:] if first == last else f"{first[5:]}–{last[5:]} 之间"
    again = "，已列过的天也会再给一遍" if any(d > first for d in given) else ""
    return f"另有 {len(rest)} 天没给（{span}{again}）；要看就点名 sections=[\"days\"]，并用 date_from={first} 接着取"


def _overview_order(d: dict) -> tuple:
    """概览挑天的先后：旷工、休息日有卡、单据被折算的天先挑，其余值得看的天按日期补满。"""
    if _ABSENT in d["issues"]:
        rank = 0
    elif d["kind"] != _WORKDAY_LABEL and d["punches"]:
        rank = 1
    elif d["adjustedRequests"]:
        rank = 2
    else:
        rank = 3
    return rank, d["date"]


def _drop_empty(v):
    if isinstance(v, dict):
        return {k: _drop_empty(x) for k, x in v.items() if not (x is None or x is False or x == [])}
    if isinstance(v, list):
        return [_drop_empty(x) for x in v]
    return v


def _slim(row: dict) -> dict:
    """结构化逐日行省略值为 null、false 或空列表的键，省单次结果的字数；unattributedPunches 为 null 表示原始打卡没取到，要留着。"""
    slim = _drop_empty(row)
    if row["unattributedPunches"] is None:
        slim["unattributedPunches"] = None
    return slim


def _fit(rows: list[dict], room: int) -> list[dict]:
    """按 JSON 长度从前往后放，放到预算为止。"""
    used, picked = 2, []
    for r in rows:
        used += len(json.dumps(r, ensure_ascii=False)) + 2
        if used > room:
            break
        picked.append(r)
    return picked


def _range(arguments: dict) -> tuple[str | None, str | None, str | None]:
    """返回 date_from、date_to 与格式错误时的提示。"""
    picked = []
    for key in ("date_from", "date_to"):
        v = str(arguments.get(key) or "").strip() or None
        if v is not None:
            try:
                if not _ISO_DATE.match(v):
                    raise ValueError
                date.fromisoformat(v)
            except ValueError:
                return None, None, f"{key} 要写成 YYYY-MM-DD，如 2026-09-01。"
        picked.append(v)
    return picked[0], picked[1], None


def _clock_text(name: str, block: dict, planned: dict, early: str, late: str) -> str:
    c, o = block["clock"], block["offsetFromExpected"]
    if c is None:
        return f"{name}：没有样本"
    off = f"；相对当天应到应走，{offset_range_text(o, early, late)}" if o else ""
    return f"{name}：{clock_range_text(c)}{off}；所排班次时刻 {'、'.join(f'{k} {v} 天' for k, v in planned.items()) or '无'}"


def _boundary(days: list[dict], rows: list[dict], spans: list[dict], date_from: str, date_to: str, natural: dict[str, list[dict]], raw: bool) -> list[dict]:
    """有卡的日子：归入了某天的卡算那天（夜班次日凌晨的下班卡算上班那天），没归入的卡算自然日；任职段外的卡只有拿到原始打卡时才看得到。
    逐日视图也含还没核算的天，只算到已核算的最后一天，进行中的周期未到的登记日不出。"""
    until = max((d["date"][:10] for d in days if d.get("calculated")), default=None)
    punch_dates = {p["day"] if p["attributed"] else d for d, ps in natural.items() for p in ps if not p["excluded"]}
    punch_dates = {d for d in punch_dates if date_from <= d <= date_to}
    issues = {r["date"] for r in rows if r["issues"]}
    covered = {r["date"] for r in rows if any(q["kind"] in _COVERING and q["status"] == _APPROVED for q in r["requests"])}
    return boundary_sides(spans, date_from, until, punch_dates, issues, covered, punch_dates if raw else None)


def _silence_text(s: dict, roster_failed: bool) -> str:
    roster = "没取到" if roster_failed else f"{s['rosterImport']['date']}（{s['rosterImport']['kind']}）" if s["rosterImport"] else "没有导入过"
    same = "没取到" if s["sameNameUnbound"] is None else "、".join(s["sameNameUnbound"]) or "没有"
    last = [] if s["lastPunchFrom"] == "skipped" else [last_punch_text(s["lastPunchDate"], s["lastPunchFrom"])]
    # 没导入过时上一句已说，不再重复
    member = [] if not roster_failed and s["rosterImport"] is None else [roster_text(s["inLatestRoster"], s["rosterImport"], not roster_failed)]
    return "；".join([employment_text(s["employment"]), *last, f"最近一次花名册导入 {roster}", *member, "已绑企微账号" if s["accountBound"] else "未绑企微账号", f"待处理未绑定账号里同名的 {same}"])


async def run(api: HrcApi, token: str, arguments: dict, today: date | None = None) -> ToolOutcome:
    query, code = str(arguments.get("employee", "")).strip(), str(arguments.get("period", "")).strip()
    raw_sections = arguments.get("sections") or []
    sections = list(dict.fromkeys([raw_sections] if isinstance(raw_sections, str) else raw_sections))
    unknown = [s for s in sections if s not in _SECTIONS]
    if unknown:
        return ToolOutcome(f"没有这些块：{'、'.join(map(str, unknown))}；可选 {'、'.join(_SECTIONS)}。", {"period": code}, is_error=True)
    detail = "days" in sections
    range_from, range_to, range_err = _range(arguments)
    if range_err:
        return ToolOutcome(range_err, {"period": code}, is_error=True)
    try:
        emp = await resolve_employee(api, token, query)
        view = await api.get_employee_period(token, code, emp["id"])
    except Unauthorized:
        raise
    except ResolveError as err:
        return ToolOutcome(str(err), {"period": code}, is_error=True)
    except Forbidden:
        return ToolOutcome("没有查看员工或周期的权限，请找管理员开通。", {"period": code}, is_error=True)
    except BackendError as err:
        if err.status == 404:
            return ToolOutcome(f"{code} 里没有这个人的数据，或周期不存在；请确认周期编码（如 2026-09）。", {"period": code}, is_error=True)
        return ToolOutcome(f"{code} 的逐日数据没读到：{err.message}", {"period": code}, is_error=True)
    except httpx.HTTPError:
        return ToolOutcome("暂时连不上后端，稍后再试。", {"period": code}, is_error=True)

    period = view.get("period") or {}
    date_from, date_to = str(period.get("dateFrom"))[:10], str(period.get("dateTo"))[:10]
    narrowed = bool(range_from or range_to)
    range_from, range_to = range_from or date_from, range_to or date_to
    if not (date_from <= range_from <= date_to and date_from <= range_to <= date_to):
        return ToolOutcome(f"{range_from} 至 {range_to} 不全在 {code}（{date_from} 至 {date_to}）里，请把日期限定在周期内。", {"period": code}, is_error=True)
    if range_from > range_to:
        return ToolOutcome(f"开始日期 {range_from} 晚于结束日期 {range_to}。", {"period": code}, is_error=True)
    days = sorted(view.get("days") or [], key=lambda d: d["date"])
    eid, account = emp["id"], _account(emp)
    dept_ids = [d["departmentId"] for d in emp.get("departments") or [] if d.get("departmentId")]
    dept_paths = ["/".join((d.get("path") or [])[1:]) for d in emp.get("departments") or []]
    last_in_period = max((d["date"][:10] for d in days if _valid_punches(d)), default=None)
    raw_mode = (view.get("summary") or {}).get("settlementMode")
    mode = None if raw_mode is None else label("settlement_mode", raw_mode)
    # 人工核算的人系统不出逐日结果，没有逐日数据不代表没打卡，也就不往前一个周期找最后打卡
    manual = mode == _MANUAL

    ((shifts, shifts_err), (groups, groups_err), (decided, decided_err), (assigns, assigns_err), (facts, facts_err),
     (lookback, lookback_err), (unbound, unbound_err), (batches, batches_err), (makeups, makeups_err), (raw_punches, punches_err),
     (workbench, workbench_err)) = await asyncio.gather(
        attempt(api.list_shifts(token), "班次"),
        attempt(api.list_groups(token), "考勤组"),
        attempt(_schedules(api, token, eid, date_from, date_to), "排班"),
        attempt(api.list_employee_assignments(token, eid), "分配"),
        attempt(_department_facts(api, token, code, dept_ids), "周期逐日数据") if dept_ids else nothing(),
        attempt(previous_last_punch(api, token, date_from, [eid]), "前一周期") if last_in_period is None and not manual else nothing(),
        attempt(api.list_unbound_accounts(token, status=reverse("unbound_status", "待处理"), max_results=UNBOUND_LIMIT), "未绑定账号"),
        attempt(api.list_import_batches(token, BATCH_LIMIT), "导入记录"),
        attempt(api.list_requests(token, "makeup", eid, date_from, date_to), "补卡单据"),
        # 跨零点班次的下班卡落在周期末的次日
        attempt(api.all_punches(token, eid, date_from, (date.fromisoformat(date_to) + timedelta(days=1)).isoformat()), "打卡"),
        attempt(api.get_period(token, code), "周期"))
    unavailable: dict[str, str] = {}
    for key, err in (("days.unattributedPunches", punches_err), ("days.nearestShift", shifts_err), ("days.decidedBy", decided_err), ("days.makeupRequests", makeups_err), ("names", groups_err), ("assignments", assigns_err),
                     ("peers", facts_err), ("silence.lastPunchDate", lookback_err), ("silence.sameNameUnbound", unbound_err),
                     ("silence.rosterImport", batches_err)):
        if err:
            unavailable[key] = err
    names = None if groups is None else {g["id"]: g.get("name") for g in groups}
    shift_list = shifts

    makeups_by_day: dict[str, list[dict]] = defaultdict(list)
    for r in makeups or []:
        makeups_by_day[str(r.get("date") or "")[:10]].append(r)
    natural = _attributed_by_date(days) if raw_punches is None else _natural_punches(raw_punches, days)
    peer_use = None if facts_err or not dept_ids else _peer_shift_use(facts or [], eid, shift_list)
    built = [_day_row(d, shift_list, decided, makeups_by_day.get(d["date"][:10], []), natural, raw_punches is not None, peer_use) for d in days]
    rows = [r for r, _ in built]
    windows = {r["date"]: own for r, own in built}
    paired = {d for d, own in windows.items() if len(own) >= 2}
    free_dates = {r["date"] for r in rows if r["kind"] == _WORKDAY_LABEL and r["scheduledShiftType"] == _FREE}
    flex_dates = {r["date"] for r in rows if r["kind"] == _WORKDAY_LABEL and r["scheduledShiftType"] == _FLEX}
    profile = {**_profile(days, free_dates, flex_dates, shift_list is not None), "shiftComparison": _shift_comparison(rows, paired)}
    if shift_list is None and days:
        unavailable[_OFFSETS_SKIPPED] = f"班次列表没取到（{shifts_err}），分不出自由打卡的天，首末卡相对应到应走的偏移没算"
    outside = None if raw_punches is None else sum(not p["attributed"] for d, ps in natural.items() if date_from <= d <= date_to for p in ps)
    first_issue = next((r["date"] for r in rows if r["issues"]), None)
    assignments = None if assigns is None else _assignments(assigns, date_from, date_to, names)
    peers, peers_text = (None, None) if facts_err else _peers(facts or [], eid, dept_paths, names)
    last, source = (last_in_period, "period" if last_in_period else "skipped") if manual else last_punch(last_in_period, eid, lookback, lookback_err)
    roster = None if batches is None else roster_import(batches)
    silence = {"employment": employment_spans(emp, date_from, date_to), "lastPunchDate": last, "lastPunchFrom": source,
               "rosterImport": roster, "inLatestRoster": in_latest_roster(emp, roster), "accountBound": bool(account),
               "sameNameUnbound": None if unbound is None else same_name_unbound(emp.get("name"), unbound)}
    boundary = None if manual or silence["employment"] is None else _boundary(days, rows, silence["employment"], date_from, date_to, natural, raw_punches is not None)
    # 点名全部天或限定日期是接着概览往下看，已知差异概览里给过，不再占预算
    repeat = detail or narrowed
    if repeat:
        related = None
    elif KNOWLEDGE is None:
        related, unavailable["related"] = None, "已知差异知识库没有装载"
    else:
        related = related_entries(KNOWLEDGE, set().union(*(_flag_names(d.get("issueFlags")) for d in days)), date_from, date_to)

    # 回显标出概览：客户端缓存的旧 schema 丢了 sections 时，模型从这里看得出点名没生效
    echo = f"{who(emp.get('name'), account)} · {'、'.join(dept_paths) or '无部门'} · {code}（{date_from} 至 {date_to}）的取证数据" + ("" if detail else _OVERVIEW_MARK)
    workdays = [r for r in rows if r["kind"] == _WORKDAY_LABEL]
    comparison = profile["shiftComparison"]
    if manual:
        parts = ["这个人这个周期是人工核算，系统不核算逐日结果，下面没有逐日数据与打卡统计"]
    else:
        parts = ([f"核算方式 {mode}"] if mode and mode != label("settlement_mode", 0) else []) + [
            f"工作日 {len(workdays)} 天，有异常 {sum(bool(r['issues']) for r in rows)} 天" + (f"，第一次在 {first_issue[5:]}" if first_issue else "")]
        if shift_list is not None and (comparison["comparedDays"] or not comparison["notComparedDays"]):
            planned = f"（其中 {comparison['plannedBaselineDays']} 天所排班次没有固定班段，按当天应到应走比）" if comparison["plannedBaselineDays"] else ""
            def dates(ds):
                return f"（{'、'.join(x[5:] for x in ds)}）" if ds else ""
            parts.append(f"排了班且有首末卡的工作日 {comparison['comparedDays']} 天{planned}里，白天班次比所排班次更贴近打卡的 "
                         f"{len(comparison['nearerShiftDates'])} 天{dates(comparison['nearerShiftDates'])}，跨夜窗口内夜班比所排班次更贴近的 "
                         f"{len(comparison['overnightNearerDates'])} 天{dates(comparison['overnightNearerDates'])}")
        if shift_list is not None and comparison["notComparedDays"]:
            kinds = "、".join(dict.fromkeys(r["scheduledShiftType"] for r in rows if _uncomparable(r, paired)))
            parts.append(f"有首末卡的工作日里 {comparison['notComparedDays']} 天所排班次是{kinds}，没有可比的应到应走，不和别的班次比")
        adjusted = [r for r in rows if any(not a["fragmentedOnly"] for a in r["adjustedRequests"])]
        if adjusted:
            parts.append(f"已通过的单据被按口径折算的 {len(adjusted)} 天（{'、'.join(r['date'][5:] for r in adjusted)}）")
        if outside:
            parts.append(f"{outside} 张卡不在本周期任何一天的打卡窗口内")
        parts.append(f"休息日有卡 {len(profile['restDayPunchDates'])} 天，其中与工作日旷工同在一周的 {len(profile['pairedWeeks'])} 周")
    if assignments is not None:
        parts.append(f"周期内分配 {len(assignments)} 段")
    if peers is not None and peers["people"]:
        parts.append(peers_text)
    if not manual:
        parts.append(last_punch_text(silence["lastPunchDate"], silence["lastPunchFrom"]))
    if boundary:
        parts.append(f"入离职日在本周期：{'；'.join(boundary_text(b) for b in boundary)}")
    if related is not None:
        parts.append(f"相关已知差异 {len(related)} 条")
    failed = [_BLOCKS[k] for k in unavailable if k in _BLOCKS]
    conclusion = ("这个周期还没有逐日数据。" if not days and not manual else "") + "；".join(parts) + "。" + (f"{'、'.join(failed)}没取到。" if failed else "")

    in_range = [r for r in rows if range_from <= r["date"] <= range_to]
    notable = [r for r in in_range if _notable(r)]
    omitted = [] if detail or manual else [r for r in in_range if not _notable(r)]
    omitted_kinds = dict(Counter(r["kind"] for r in omitted))
    listed = in_range if detail or manual else notable
    # 概览先挑要紧的天，放不下预算时也先保住它们；点名全部天按日期从前往后给
    candidates = listed if detail or manual else sorted(notable, key=_overview_order)[:_OVERVIEW_DAYS]
    span = f"{range_from[5:]}–{range_to[5:]}，" if narrowed else ""
    picked_first = not detail and not manual and len(notable) > _OVERVIEW_DAYS

    def day_block(shown: list[dict], more: str) -> list[str]:
        if manual:
            return ["核算方式取自这个人本周期的汇总：人工核算，系统不出逐日结果。"]
        kinds = "有异常 / 单据 / 单据被折算 / 纠正 / 休息日有卡 / 有卡不在本周期任何窗口 / 有别的班次比所排更贴近打卡"
        lines, listed_days = _day_lines([r for r in shown if _notable(r)], in_range, _TEXT_ROWS)
        order = "，先挑旷工、休息日有卡、单据被折算的天，再按日期" if picked_first else ""
        out = [f"逐日（{span}{kinds}的天共 {len(notable)} 天{order}；下面列出 {listed_days} 天，除日期外相同的相邻天并成一行）："
               if notable else f"逐日：{span}没有需要看的天（没有{kinds}的天）", *lines]
        if omitted:
            out.append(f"  {'其余' if notable else '全部'} {len(omitted)} 天（{'、'.join(f'{k} {n} 天' for k, n in omitted_kinds.items())}）没有上面这些情况，没列出")
        if more:
            out.append(f"  {more}")
        return out
    basis = [] if manual else [
        "只含后端已给出的逐日数据；首末卡的「有一半在」是把天按时刻排开后中间那一半的范围，只是描述，没有据此筛掉任何天。比班次不看卡归入了哪一天："
        "所排班次按它自己的窗口收卡（不跨零点取当天自然日的卡，跨零点取当天 12:00 到次日 12:00 的卡，技术取法，不是业务口径），"
        "别的白天班次取当天自然日的首末卡；所排班次不跨零点时，夜班另在跨夜窗口里比，单独列出。"
        "只看打卡时刻分不清「下班晚」和「上夜班」：跨夜窗口把当天晚走的卡和次日早到的卡配成一对。"
        "首末卡分布不用这些窗口，取后端归入每一天的卡（作废与被取代的不算；夜班次日凌晨的下班卡算上班那天，末卡可以是次日的钟点，偏移按日期算），所以与上面比班次用的卡不同。比班次的时刻差按 24 小时环计算。别的班次按班次定义的应到应走算；所排班次有固定班段时也按定义算，弹性班没有固定班段，按当天应到应走（区间内到岗即应到）算。"]
    days_at = len(basis)
    if not manual:
        basis.append(_clock_text("工作日首卡", profile["firstPunch"], profile["plannedStarts"], "早到", "晚到"))
        basis.append(_clock_text("工作日末卡", profile["lastPunch"], profile["plannedEnds"], "早走", "晚走"))
        if profile["offsetNote"]:
            basis.append(profile["offsetNote"])
        if _OFFSETS_SKIPPED in unavailable:
            basis.append(unavailable[_OFFSETS_SKIPPED])
    for w in profile["pairedWeeks"]:
        basis.append(f"  {w['weekStart'][5:]} 那一周：休息日有卡 {'、'.join(x[5:] for x in w['restDayPunchDates'])}，工作日旷工 {'、'.join(x[5:] for x in w['workdayAbsentDates'])}")
    if assignments is not None:
        basis.append("分配：" + ("；".join(f"{a['effectiveDate']} 至 {a['expiryDate'] or '不限'} {a['group'] or '组名没取到'}（{a['source']}）" for a in assignments) or "周期内没有分配"))
    basis.append(_silence_text(silence, bool(batches_err)))
    completeness = None if workbench is None else data_completeness(workbench, today)
    if note := completeness_text(completeness):
        # 齐备度按整个周期算，与此人有没有单据无关；说明范围，免得读成此人的数据没导全
        basis.append("本周期全公司的" + note + (f"：{workbench_err}" if workbench_err else ""))
    if repeat:
        basis.append(f"{_RELATED_REPEATED}。")
    elif related:
        basis.append(f"相关已知差异 {len(related)} 条（文字只列企微说法的第一句，全文与我们怎么算看结构化 related）：")
        basis += [f"  - {related_text(r)}" for r in related]
    basis += [f"{_BLOCKS[k]}没取到：{v}" for k, v in unavailable.items() if k in _BLOCKS]
    basis += [f"{_FIELDS[k]}没取到：{v}" + ("；最贴近的班次与首末卡分布只用了归入各天的卡" if k == "days.unattributedPunches" else "")
              for k, v in unavailable.items() if k in _FIELDS]

    structured = {"employee": {"employeeId": eid, "account": account, "name": emp.get("name") or None, "accountBound": bool(account), "departments": dept_paths},
                  "period": code, "dateFrom": date_from, "dateTo": date_to, "settlementMode": mode, "daysCalculated": not manual, "days": [],
                  "daysOmitted": None if detail or manual else {"count": len(omitted), "kinds": omitted_kinds}, "detail": detail, "truncated": {}, "profile": profile, "assignments": assignments,
                  "firstIssueDate": first_issue, "peers": peers, "silence": silence, "boundary": boundary, "related": related, "dataCompleteness": completeness, "unavailable": unavailable}

    def result(shown: list[dict]) -> tuple[str, dict]:
        """shown 是放进结构化的天（按挑选的先后）；文字依据的逐日行、截断提示都跟着它走。"""
        shown = sorted(shown, key=lambda r: r["date"])
        given = {r["date"] for r in shown}
        rest = [r["date"] for r in listed if r["date"] not in given]
        more = _more_days(rest, given) if rest else ""
        tail = (more + "。") if rest else ("" if detail or manual else _NEXT_ALL_DAYS)
        text = four_parts(echo, conclusion, "\n".join([*basis[:days_at], *day_block(shown, more), *basis[days_at:]]), _NEXT + tail)
        return text, {**structured, "days": [_slim(r) for r in shown], "truncated": {"days": len(rest)} if rest else {}}
    # 先按全给的文字与「全没给」的截断数算出剩给逐日行的预算；文字随实际给出的行变化，超了就收紧再放一次
    widest, _ = result(candidates)
    room = _RESULT_BUDGET - _BUDGET_SLACK - len(widest) - len(json.dumps({**structured, "truncated": {"days": len(listed)}}, ensure_ascii=False))
    while True:
        text, final = result(candidates[:len(_fit([_slim(r) for r in candidates], room))])
        over = len(text) + len(json.dumps(final, ensure_ascii=False)) - _RESULT_BUDGET
        if over <= 0 or not final["days"]:
            return ToolOutcome(text, final)
        room -= over + _BUDGET_SLACK


SPEC = ToolSpec(name="hrc_get_employee_evidence", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Periods", handler=run)
