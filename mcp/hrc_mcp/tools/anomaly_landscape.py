import asyncio
import json
from collections import Counter, defaultdict
from datetime import date, timedelta

import httpx

from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..changes import resolve
from ..changes.resolve import ResolveError
from ..days import _flag_names, _parse_utc
from ..evidence import quartiles, ratio_to_median, related_entries
from ..knowledge import KnowledgeBase
from ..labels import label, reverse
from ..periods import completeness_text, data_completeness
from ..text import four_parts
from . import ToolOutcome, ToolSpec
from .evidence_common import (BATCH_LIMIT, NO_NAME, REQUEST_KINDS, UNBOUND_LIMIT, WORKDAY, all_requests, attempt, boundary_sides, boundary_text, employment_spans, employment_text, first_sentence, group_text, in_latest_roster,
                              last_punch, last_punch_text, nothing, offset_range_text, previous_last_punch, related_text, ratio_text, roster_import, roster_text, same_name_unbound, who)
from .period_issues import MAX_LIMIT

# 技术常量：每块最多返回的行数，防止回包过大；不是业务口径
_ROW_LIMIT = 50
# 技术常量：文字依据里每块列出的行数，其余看结构化数据
_TEXT_ROWS = 5
# 不点名 sections 时给概览：客户端对单次工具结果有上限（Claude Code 超了只存盘让模型另读），以下都是技术常量
_OVERVIEW_ROWS = {"days": _TEXT_ROWS, "silent": 15, "boundary": 10}
# 技术常量：单次工具结果的字符预算（文字加结构化 JSON），放不下的行截掉；余量留给截断说明里的数字
_RESULT_BUDGET = 25000
_BUDGET_SLACK = 200
# 超出预算时减行的先后：越靠后越晚减，日期块最后减
_TRIM_ORDER = ("people", "pending", "boundary", "silent", "groups", "related", "days")
_OVERVIEW_GROUPS = 5
# 技术常量：每个日期、每个组附几个整天旷工者，供挑代表，不是抽样口径
_SAMPLE_PEOPLE = 5
# 技术常量：无卡摘要里「都没有」一类点名的人数上限，其余只给人数
_NONE_OF_THESE_LIMIT = 10

_SECTIONS = {"days": "日期", "groups": "考勤组 × 班次", "silent": "按最后打卡日排的人", "boundary": "入离职日前后", "pending": "审批中单据", "related": "已知差异", "people": "异常人"}
_FROM_FACTS = {"days", "groups", "silent", "boundary", "pending", "related"}
# 全部异常人与 hrc_list_period_issues 重复，只在点名要时才取
_DEFAULT_SECTIONS = [k for k in _SECTIONS if k != "people"]
_MISSING = {"MissingCheckIn", "MissingCheckOut"}
_FREE = label("shift_type", 2)
# 自由打卡的应到时刻是当天零点，首卡减它不是到岗早晚
_FREE_NOTE = "自由打卡没有固定应到时刻"
_FLEX = label("shift_type", 1)
# 弹性班区间内到岗即应到，偏移按当天应到算才不会把准时到岗算成晚到
_FLEX_NOTE = "弹性班按当天应到（区间内到岗即应到）算"
# 组层面的首卡样本是一人一天一个，单位是人天
_PERSON_DAYS = "人天"
# 能把一段时间整个盖住的单据只有请假和出差
_COVERING_KINDS = (("请假", "leave"), ("出差", "business-trip"))
# 块内某一项没取到时 unavailable 的键写成「块.字段」，文字里用这些叫法
_FIELDS = {"calendar": "节假日日历条目", "names": "考勤组与班次名称", "silent.names": "考勤组名称", "boundary.names": "考勤组名称", "days.names": "考勤组名称", "lastPunchDate": "前一周期的最后打卡日", "coveredBy": "已通过的请假 / 出差",
           "sameNameUnbound": "同名未绑定账号", "rosterImport": "花名册导入日期", "employment": "任职记录", "employeeNames": "整天旷工者的姓名"}
_NEXT = ("这是取证数据，不是结论；分析时每条结论须标推测，并附依据与核实办法，推测不能直接作为改动的理由。"
         "转述给 HR 时不念条目编号、不给置信度百分比，有与推测不符的事实（反证）要写明。"
         "对照哪些候选原因用 hrc_list_anomaly_causes；要深挖某人用 hrc_get_employee_evidence。"
         "数据齐备度有提示时，先告诉 HR 哪类数据没导全或数字可能过时，再分析其余异常。")

# 由 server.build_app 注入；没装载时 related 一块写没取到
KNOWLEDGE: KnowledgeBase | None = None

DESCRIPTION = (
    "取证类：给一个周期（可按部门 / 考勤组缩小）的异常全局数据，供分析配置或数据问题——逐日应出勤与整天旷工人数及相对中位数的倍数、日类型、排班来源（其中几人按例外排班）与节假日日历条目；"
    "考勤组 × 班次的迟到人天占比与首卡偏移分位数；按最后打卡日从早到晚的人（可用 silent_since_days 缩小）及其最后打卡日、此后的单据、任职与离职日期、账号绑定、花名册导入日期与是否在最近一次花名册里；入离职日在本周期的人登记日期与首次 / 最后打卡日的相差天数及其间的异常天数；审批中单据与异常日的交集；相关已知差异条目；点名要时给全部异常人。"
    "只给数字与排序，不给原因；数据供分析，结论须标推测并附依据与核实办法。HR 要分析某月的异常（「帮我分析一下 9 月的异常」）时用它。不传 sections 给概览（前几个日期、前几个组、无卡名单前几人、已知差异只给企微口径），要某块全部行再按 sections 点名取。"
    "不要用它回答谁有异常（用 hrc_list_period_issues），也不要用它查某天为什么这么判（用 hrc_explain_day）；深挖某个人用 hrc_get_employee_evidence。"
)
INPUT_SCHEMA = {"type": "object", "properties": {
    "period": {"type": "string", "description": "周期编码，如 2026-09"},
    "department": {"type": "string", "description": "部门名或完整路径，含下级"},
    "group": {"type": "string", "description": "考勤组名"},
    "sections": {"type": "array", "items": {"type": "string", "enum": [*_SECTIONS]},
                 "description": "点名取这几块的全部行（各块仍有行数上限），块名与输出键相同；不传则给除 people 外各块的概览，people（全部异常人）要点名才取"},
    "silent_since_days": {"type": "integer", "minimum": 0,
                          "description": "可选，只列最后打卡日早于已核算最后一天这么多天的人；不传时按最后打卡日从早到晚列出范围内全部有已核算工作日的人，不设天数"}},
    "required": ["period"]}
_ROWS = {"type": ["array", "null"], "items": {"type": "object"}}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "period": {"type": "string"}, "dateFrom": {"type": "string"}, "dateTo": {"type": "string"},
    "overview": {"type": ["object", "null"], "description": "范围内全部已核算天的异常概况（不受行数上限影响）：people（有异常的人数）、issueDays（异常人天）、correctedDays（其中已纠正的天）、unreviewedEmployees（同样筛选范围内还有未复核的天的人数，没取到时为 null）、byType（旷工 / 迟到 / 早退 / 缺上班卡 / 缺下班卡 各自的 days 与 people，一天可命中多种）；逐日数据没取到时为 null"},
    "days": {**_ROWS, "description": "每个日期：scheduled、fullDayAbsent、missingPunch、punched、noPunchWithRequest（应出勤、没打卡、当天有请假 / 外出 / 出差分钟）、fullDayAbsentRate、ratioToMedian、dayKinds、decidedBy（按排班来源计数：员工 / 考勤组排班覆盖即例外排班、节假日日历、考勤组排班规律；例外排班定的天不看日历与作息）、calendar（含 isActive，停用的日历照列）、"
                                     "samplePeople（几个整天旷工者，供挑代表：name 姓名、account 企微账号，各自取不到为 null；按账号字母序，没有账号的按姓名、排在后面）、byGroup（按考勤组名：scheduled、fullDayAbsent、punched、noPunchWithRequest、decidedBy、samplePeople；概览只列整天旷工最多的几个组、不带 samplePeople，byGroupMore 为没列的组数）；按倍数从高到低"},
    "groups": {**_ROWS, "description": "考勤组 × 班次：people、workdays、lateRate、offset（首卡减当天应到的分钟分位数；弹性班的当天应到按到岗推算，区间内到岗即应到，offsetNote 写明；"
                                       "自由打卡为 null，offsetNote 写明没有固定应到时刻）、zeroPunchPeople、settlementModes（工作日按核算方式计数）；按偏移中位数的绝对值从大到小（提前到岗多的负值同样排在前面），没有偏移的排最后"},
    "silent": {**_ROWS, "description": "account（企微账号，没有时为 null）、name（姓名，取不到为 null）、department、group、employment（与周期重叠的任职段：hireDate、leaveDate，leaveDate 为 null 即没登记离职）、"
                                       "calculatedDays（周期内已核算的天数）、lastPunchDate、lastPunchFrom、issueDaysAfter、coveredBy、accountBound、sameNameUnbound、rosterImport、"
                                       "inLatestRoster（最近一次花名册导入那天在不在职：花名册是完整名单、不在册的人按离职处理，所以那天在职即在那份花名册里；"
                                       "true 在、false 不在，花名册导入日期或任职记录没取到、没导入过花名册时为 null）、"
                                       "settlementModes（工作日按核算方式计数；全勤推定、人工核算的天没有打卡不等于没来）、noWorkdayPunch（整周期工作日没有打卡）、"
                                       "leaveInPeriod（登记的离职日在本周期内）；explained（有已通过单据覆盖、或有全勤推定 / 人工核算的天、或离职日在本周期即为 true；都查过且都没有为 false；覆盖单据或离职日没取全又没有一项为真为 null）；"
                                       "离职日在本周期的排在其余人之后；其余人里 noWorkdayPunch 为 true 且 explained 不是 true 的排最前，再按最后打卡日从早到晚，没打过卡的在最前；只排序不筛，超出行数上限截断"},
    "boundary": {**_ROWS, "description": "登记的入职日或离职日落在已核算范围内的人，一侧一行：account（企微账号，没有时为 null）、name（姓名，取不到为 null）、department、group、"
                                         "side（hire 入职 / leave 离职）、registeredDate（登记的日期）、punchDate（任职段内首次打卡日 / 最后打卡日，没有卡为 null）、"
                                         "gapFrom、gapTo、gapDays（入职日到首次打卡前一天、最后打卡次日到离职日的自然日数，没有相差为 0）、issueDaysInGap（其中有异常的天）、"
                                         "coveredDaysInGap（其中有已通过的请假 / 出差分钟的天）、settlementModes（空档里的工作日按核算方式计数；全勤推定、人工核算的天没有打卡不等于没来）、punchDatesOutside（全局只看已核算的天，看不到任职段外的卡，恒为 null，要看用 hrc_get_employee_evidence）；"
                                         "按空档里的异常天数、再按相差天数从多到少，不设门槛、不筛"},
    "silentSummary": {"type": ["object", "null"], "description": "silent 的分类计数：不传天数时对整周期工作日无卡的人，传了对筛出的全部人；"
                                                                 "coveredByRequests、presumedOrManual、leaveInPeriod、noneOfThese（没有任何解释的人数），几类可重叠，没取到为 null；"
                                                                 "noneOfTheseNames（noneOfThese 那些人的「姓名（账号）」，最多列 10 个）、noneOfTheseMore（没列出的人数）"},
    "pending": {**_ROWS, "description": "审批中单据与异常日的交集，一人一行：account（企微账号，没有时为 null）、name（姓名，取不到为 null）、days、dates、kinds"},
    "related": {**_ROWS, "description": "周期内出现过的异常类型相关的已知差异条目，只作参考，不表示适用于哪一天；每条 id、category（A 规则配置 / B 设计口径 / C 代码缺陷 / 企微 / 数据）、status、authority（ours 以我们为准 / wecom 以企微为准、要我们改 / data 先补数据）、direction（谁偏高偏低）、metric（对应的指标）、claim、ours；带日期的条目只在日期落在本周期时给，已修复的代码缺陷不给"},
    "people": {**_ROWS, "description": "全部异常人，一人一行：account（企微账号，没有时为 null）、name（姓名，取不到为 null）、department、group 与各类异常天数；sections 点名 people 才取，否则为 null"},
    "dataCompleteness": {"type": ["object", "null"], "description": "周期的数据齐备度，与 hrc_get_period_status 同一口径：stale（数字可能已过时，已封账为 false）、staleReasons、"
                                                                   "importCoverage（每种导入一行：kind、coverage 覆盖区间或没导过、hints 因账号未关联跳过的行数）、started（周期已开始）、"
                                                                   "inProgress（已开始未结束：数据本来只到今天，没覆盖到周期末不算没导全）；周期视图没取到为 null"},
    "unavailable": {"type": "object", "description": "没取到的块（或 silent.<字段>）及原因"},
    "truncated": {"type": "object", "description": "没列全的块及另有的行数（行数上限或单次结果预算所致：放不下预算时各块先减到文字依据列的几行，日期块最后减）；概览没列全时按 sections 点名可取全部，点名后仍没列全就按 department / group 缩小范围"},
    "detail": {"type": "boolean", "description": "true 为点名取的全部行，false 为概览"}}}


def _day(row: dict) -> str:
    return str(row.get("date") or row.get("dateFrom") or "")[:10]


def _workday(row: dict) -> bool:
    return row.get("kind") in WORKDAY


# 例外排班定的天：日历与考勤组作息都不起作用，分析日类型时要先看它
_OVERRIDE_LABELS = {label("schedule_decided_by", 0), label("schedule_decided_by", 1)}


def _decided_by(rows: list[dict]) -> dict[str, int]:
    """按排班来源计数；后端没给来源的行不计。"""
    return dict(Counter(label("schedule_decided_by", r["decidedBy"]) for r in rows if r.get("decidedBy") is not None))


def _override_count(decided: dict[str, int]) -> int:
    return sum(n for k, n in decided.items() if k in _OVERRIDE_LABELS)


def _override_text(day: dict) -> str:
    """这天有人按例外排班时说出人数与所在的组。"""
    total = _override_count(day["decidedBy"])
    if not total:
        return ""
    groups = "、".join(f"{g['group']} {n}" for g in day["byGroup"] if (n := _override_count(g["decidedBy"])))
    return f"；其中按例外排班（排班覆盖）定的 {total} 人" + (f"（{groups}）" if groups else "")


def _punched(row: dict) -> bool:
    return (row.get("punchCount") or 0) > 0


def _full_absent(row: dict) -> bool:
    absent = row.get("absentMinutes") or 0
    return absent > 0 and absent >= (row.get("scheduledMinutes") or 0)


def _modes(rows: list[dict]) -> dict[str, int]:
    """工作日按核算方式计数。只作标注：全勤推定、人工核算的天没有打卡不说明人没来，但行照列，不筛。"""
    return dict(Counter(label("settlement_mode", r["settlementMode"]) for r in rows if _workday(r) and r.get("settlementMode") is not None))


def _special_modes(modes: dict[str, int]) -> str:
    special = {k: v for k, v in modes.items() if k != label("settlement_mode", 0)}
    return "核算方式 " + "、".join(f"{k} {v} 天" for k, v in modes.items()) if special else ""


def _late(row: dict) -> bool:
    return (row.get("lateMinutes") or 0) > 0 or "Late" in _flag_names(row.get("issueFlags"))


def _pct(value: float | None) -> str:
    return "—" if value is None else f"{value:.0%}"


def _no_punch_with_request(row: dict) -> bool:
    """应出勤却没打卡、当天有请假 / 外出 / 出差分钟的人：在应出勤、有打卡、整天旷工三个数之间差的那部分。"""
    minutes = (row.get("leaveMinutes") or 0) + (row.get("outingMinutes") or 0) + (row.get("businessTripMinutes") or 0)
    return _workday(row) and not _punched(row) and minutes > 0


def _samples(rows: list[dict], names: dict | None) -> list[dict]:
    """整天旷工者按账号字母序取前几个；没绑账号的按姓名，排在后面。每人 name 与 account 都给，各自可空。"""
    people = [{"name": (names or {}).get(r.get("employeeId")), "account": r.get("weComAccount") or None} for r in rows if _workday(r) and _full_absent(r)]
    people.sort(key=lambda p: (p["account"] is None, p["account"] or p["name"] or NO_NAME))
    return people[:_SAMPLE_PEOPLE]


def _any_full_absent(facts: list[dict]) -> bool:
    return any(_workday(r) and _full_absent(r) for r in facts)


def _by_group(rows: list[dict], group_names: dict | None, names: dict | None) -> list[dict]:
    by_gid: dict[str | None, list[dict]] = defaultdict(list)
    for r in rows:
        by_gid[r.get("attendanceGroupId")].append(r)
    # 只给组名不给 Id：每天每组重复一遍 Guid 只占篇幅；名单没取到时写「组名没取到」，不编名字
    out = [{"group": group_text(gid, group_names), "scheduled": sum(map(_workday, rs)),
            "fullDayAbsent": sum(_workday(r) and _full_absent(r) for r in rs), "punched": sum(map(_punched, rs)),
            "noPunchWithRequest": sum(map(_no_punch_with_request, rs)), "decidedBy": _decided_by(rs), "samplePeople": _samples(rs, names), "_gid": str(gid)}
           for gid, rs in by_gid.items()]
    out.sort(key=lambda g: (-g["fullDayAbsent"], -g["scheduled"], g["group"], g["_gid"]))
    return [{k: v for k, v in g.items() if k != "_gid"} for g in out]


def _days_block(facts: list[dict], calendars: list[dict] | None, group_names: dict | None, names: dict | None) -> list[dict]:
    by_date: dict[str, list[dict]] = defaultdict(list)
    for r in facts:
        by_date[_day(r)].append(r)
    entries: dict[str, list[dict]] = defaultdict(list)
    for c in calendars or []:
        for e in c.get("entries") or []:
            # 停用的日历照列并标出来：日历被停用本身就是要核对的事实
            entries[_day(e)].append({"calendar": c.get("name"), "isActive": c.get("isActive") is not False, "type": label("holiday_entry_type", e.get("type")),
                                     "description": e.get("description"), "source": label("holiday_entry_source", e.get("source"))})
    rows = []
    for d, rs in sorted(by_date.items()):
        scheduled = sum(_workday(r) for r in rs)
        absent = sum(_workday(r) and _full_absent(r) for r in rs)
        rows.append({"date": d, "scheduled": scheduled, "fullDayAbsent": absent,
                     "missingPunch": sum(bool(_flag_names(r.get("issueFlags")) & _MISSING) for r in rs),
                     "punched": sum(_punched(r) for r in rs), "noPunchWithRequest": sum(map(_no_punch_with_request, rs)),
                     "fullDayAbsentRate": round(absent / scheduled, 4) if scheduled else None,
                     "dayKinds": dict(Counter(label("day_kind", r.get("kind")) for r in rs)), "decidedBy": _decided_by(rs),
                     "calendar": None if calendars is None else entries.get(d, []), "samplePeople": _samples(rs, names),
                     "byGroup": _by_group(rs, group_names, names)})
    # 应出勤为 0 的日子没有占比，不进中位数
    rates = [r["fullDayAbsentRate"] for r in rows if r["fullDayAbsentRate"] is not None]
    for r in rows:
        ratio = None if r["fullDayAbsentRate"] is None else ratio_to_median(r["fullDayAbsentRate"], rates)
        r["ratioToMedian"] = None if ratio is None else round(ratio, 2)
    rows.sort(key=lambda r: (-(r["ratioToMedian"] or 0), -(r["fullDayAbsentRate"] or 0), r["date"]))
    return rows


def _offset(row: dict) -> int | None:
    """首卡减当天应到；弹性班的当天应到按到岗推算，与班次名义起点不同。"""
    if not row.get("expectedStartUtc") or not row.get("firstCheckInUtc"):
        return None
    return round((_parse_utc(row["firstCheckInUtc"]) - _parse_utc(row["expectedStartUtc"])).total_seconds() / 60)


def _groups_block(facts: list[dict], group_names: dict | None, shift_names: dict | None, free: set[str], flex: set[str]) -> list[dict]:
    combos: dict[tuple, list[dict]] = defaultdict(list)
    for r in facts:
        if _workday(r):
            combos[(r.get("attendanceGroupId"), r.get("shiftId"))].append(r)
    rows = []
    for (gid, sid), rs in combos.items():
        punches: dict[str, int] = defaultdict(int)
        for r in rs:
            punches[r.get("employeeId")] += r.get("punchCount") or 0
        offsets = [] if sid in free else [o for o in map(_offset, rs) if o is not None]
        rows.append({"groupId": gid, "group": (group_names or {}).get(gid), "shiftId": sid, "shift": (shift_names or {}).get(sid),
                     "people": len(punches), "workdays": len(rs), "lateRate": round(sum(map(_late, rs)) / len(rs), 4),
                     "offset": quartiles(offsets), "offsetNote": _FREE_NOTE if sid in free else _FLEX_NOTE if sid in flex else None, "zeroPunchPeople": sum(n == 0 for n in punches.values()), "settlementModes": _modes(rs)})
    # 按绝对值排：整组提前很多到岗（中位数为负）与晚到一样要看得见，不能沉到后面
    rows.sort(key=lambda g: (g["offset"] is None, -abs(_median(g)), -_median(g), str(g["group"]), str(g["groupId"])))
    return rows


def _median(g: dict) -> float:
    return g["offset"]["median"] if g["offset"] else 0


def _silent_candidates(facts: list[dict], since_days: int | None) -> tuple[list[dict], str | None]:
    """返回候选人与比较基准日。不传天数时是范围内全部有已核算工作日的人；传了才按最后打卡日筛。
    基准取已核算的最后一天：进行中的周期，周期末还没到，按它算会把所有人都算进来。"""
    by_emp: dict[str, list[dict]] = defaultdict(list)
    for r in facts:
        by_emp[r.get("employeeId")].append(r)
    reference = max((_day(r) for r in facts), default=None)
    cutoff = None if since_days is None or reference is None else (date.fromisoformat(reference) - timedelta(days=since_days)).isoformat()
    out = []
    for eid, rs in by_emp.items():
        if not any(map(_workday, rs)):
            continue
        last = max((_day(r) for r in rs if _punched(r)), default=None)
        if cutoff is None or last is None or last < cutoff:
            rs.sort(key=_day)
            out.append({"employeeId": eid, "rows": rs, "last": last, "noWorkdayPunch": not any(_workday(r) and _punched(r) for r in rs)})
    return out, cutoff


def _next_day(day: str | None, date_from: str) -> str:
    return (date.fromisoformat(day) + timedelta(days=1)).isoformat() if day else date_from


async def _silent_block(api, token, facts, since_days, date_from, date_to, group_names, employees, employees_err, unavailable) -> list[dict]:
    candidates, _ = _silent_candidates(facts, since_days)
    if not candidates:
        return []
    no_punch = [c["employeeId"] for c in candidates if c["last"] is None]
    (lookback, lookback_err), (unbound, unbound_err), (batches, batches_err) = await asyncio.gather(
        attempt(previous_last_punch(api, token, date_from, no_punch), "前一周期") if no_punch else nothing(),
        attempt(api.list_unbound_accounts(token, status=reverse("unbound_status", "待处理"), max_results=UNBOUND_LIMIT), "未绑定账号"),
        attempt(api.list_import_batches(token, BATCH_LIMIT), "导入记录"))
    lasts = {c["employeeId"]: last_punch(c["last"], c["employeeId"], lookback, lookback_err) for c in candidates}
    # 最后打卡在前一周期的人，从那天之后到本周期开始之间的长单据也算覆盖，取单要从最早的那天起
    after_from = min(_next_day(last, date_from) for last, _ in lasts.values())
    approved, approved_err = await attempt(all_requests(api, token, _COVERING_KINDS, after_from, date_to, reverse("request_status", "已通过")), "单据")
    for key, err in (("lastPunchDate", lookback_err), ("coveredBy", approved_err), ("sameNameUnbound", unbound_err or employees_err), ("rosterImport", batches_err),
                     ("employment", employees_err)):
        if err:
            unavailable[f"silent.{key}"] = err
    by_id = {e["id"]: e for e in employees or []}
    names = {eid: e.get("name") for eid, e in by_id.items()}
    roster = None if batches is None else roster_import(batches)
    rows = []
    for c in candidates:
        eid, rs = c["employeeId"], c["rows"]
        last, source = lasts[eid]
        after = _next_day(last, date_from)
        covered = None if approved is None else sorted(
            ({"kind": zh, "from": _day(req), "to": str(req.get("dateTo") or "")[:10]} for zh, req in approved
             if req.get("employeeId") == eid and str(req.get("dateTo") or "")[:10] >= after), key=lambda x: x["from"])
        account = rs[-1].get("weComAccount")
        same_name = None if unbound is None or employees is None else same_name_unbound(names.get(eid), unbound)
        gid = rs[-1].get("attendanceGroupId")
        employment = None if employees is None else employment_spans(by_id.get(eid), date_from, date_to)
        rows.append({"account": account or None, "name": names.get(eid), "department": rs[-1].get("departmentName"),
                     "groupId": gid, "group": (group_names or {}).get(gid), "lastPunchDate": last, "lastPunchFrom": source,
                     "employment": employment, "calculatedDays": len(rs),
                     "issueDaysAfter": sum(1 for r in rs if _flag_names(r.get("issueFlags")) and (not last or _day(r) > last)),
                     "coveredBy": covered, "accountBound": bool(account), "sameNameUnbound": same_name, "rosterImport": roster,
                     "inLatestRoster": None if employees is None else in_latest_roster(by_id.get(eid), roster),
                     "settlementModes": _modes(rs), "noWorkdayPunch": c["noWorkdayPunch"],
                     "leaveInPeriod": None if employment is None else any(date_from <= (s["leaveDate"] or "") <= date_to for s in employment)})
    for r in rows:
        r["explained"] = _explained(r)
    rows.sort(key=_silent_order)
    return rows


def _silent_order(row: dict) -> tuple:
    """只排序不筛：离职日在本周期的已有登记，排在其余人之后；其余人里整周期工作日无卡又没有任何解释的排最前，再按最后打卡日从早到晚（没打过卡的在最前）。
    「没有解释」只对整周期无卡的人有意义：还在打卡的人没有要解释的，explained 为 false 不能因此排到停卡的人前面。"""
    unexplained_silent = row["noWorkdayPunch"] and row["explained"] is not True
    return (bool(row["leaveInPeriod"]), not unexplained_silent, row["lastPunchDate"] is not None, row["lastPunchDate"] or "", _who_text(row))


def _explained(row: dict) -> bool | None:
    """无卡有没有现成的解释：已通过单据覆盖、有全勤推定 / 人工核算的天、离职日在本周期，任一为真即 true；都查过且都没有为 false；没查全又没有一项为真为 null。"""
    if row["coveredBy"] or _special_modes(row["settlementModes"]) or row["leaveInPeriod"]:
        return True
    return None if row["coveredBy"] is None or row["leaveInPeriod"] is None else False


def _boundary_block(facts: list[dict], date_from: str, group_names: dict | None, employees: list[dict]) -> list[dict]:
    """入离职日与首末打卡日对比，只到已核算的最后一天：进行中的周期，以后的日子还没有卡。"""
    by_emp: dict[str, list[dict]] = defaultdict(list)
    for r in facts:
        by_emp[r.get("employeeId")].append(r)
    until = max((_day(r) for r in facts), default=None)
    by_id = {e["id"]: e for e in employees}
    rows = []
    for eid, rs in by_emp.items():
        emp = by_id.get(eid)
        spans = employment_spans(emp, date_from, until) if emp and until else None
        if not spans:
            continue
        rs.sort(key=_day)
        punch_dates = {_day(r) for r in rs if _punched(r)}
        issue_dates = {_day(r) for r in rs if _flag_names(r.get("issueFlags"))}
        covered = {_day(r) for r in rs if (r.get("leaveMinutes") or 0) + (r.get("businessTripMinutes") or 0) > 0}
        account = rs[-1].get("weComAccount") or None
        gid = rs[-1].get("attendanceGroupId")
        for side in boundary_sides(spans, date_from, until, punch_dates, issue_dates, covered):
            gap = [r for r in rs if side["gapDays"] and side["gapFrom"] <= _day(r) <= side["gapTo"]]
            rows.append({"account": account, "name": emp.get("name"), "department": rs[-1].get("departmentName"),
                         "groupId": gid, "group": (group_names or {}).get(gid), **side, "settlementModes": _modes(gap)})
    rows.sort(key=lambda r: (-r["issueDaysInGap"], -r["gapDays"], _who_text(r), r["side"]))
    return rows


def _who_text(row: dict) -> str:
    return who(row["name"], row["account"])


def _silent_summary(rows: list[dict], since_days: int | None, cutoff: str | None) -> dict:
    """不传天数时只对整周期工作日无卡的人分类计数，传了对筛出的全部人计数；几类可重叠，没取到的一类为 null。"""
    scope = [r for r in rows if r["noWorkdayPunch"]] if since_days is None else rows
    covered_known = all(r["coveredBy"] is not None for r in scope)
    leave_known = all(r["leaveInPeriod"] is not None for r in scope)
    none_known = all(r["explained"] is not None for r in scope)
    none_of = [_who_text(r) for r in scope if r["explained"] is False]
    return {"scope": "整周期工作日无卡" if since_days is None else f"最后打卡早于 {cutoff}", "people": len(scope),
            "coveredByRequests": sum(bool(r["coveredBy"]) for r in scope) if covered_known else None,
            "presumedOrManual": sum(bool(_special_modes(r["settlementModes"])) for r in scope),
            "leaveInPeriod": sum(bool(r["leaveInPeriod"]) for r in scope) if leave_known else None,
            "noneOfThese": len(none_of) if none_known else None,
            "noneOfTheseNames": none_of[:_NONE_OF_THESE_LIMIT] if none_known else None,
            "noneOfTheseMore": max(len(none_of) - _NONE_OF_THESE_LIMIT, 0) if none_known else None}


def _pending_block(facts: list[dict], requests: list[tuple[str, dict]], names: dict | None) -> list[dict]:
    issue_days: dict[str, set[str]] = defaultdict(set)
    latest: dict[str, dict] = {}
    for r in facts:
        if _flag_names(r.get("issueFlags")):
            issue_days[r.get("employeeId")].add(_day(r))
            latest[r.get("employeeId")] = r
    hits: dict[str, dict] = {}
    # 单据上带着姓名，不必为此再取员工名单
    req_names = {req.get("employeeId"): req["employeeName"] for _, req in requests if req.get("employeeName")}
    for zh, req in requests:
        eid = req.get("employeeId")
        lo, hi = _day(req), str(req.get("dateTo") or req.get("date") or "")[:10]
        dates = {d for d in issue_days.get(eid, ()) if lo <= d <= hi}
        if dates:
            hit = hits.setdefault(eid, {"dates": set(), "kinds": set()})
            hit["dates"] |= dates
            hit["kinds"].add(zh)
    rows = []
    for eid, h in hits.items():
        account = latest[eid].get("weComAccount") or None
        rows.append({"account": account, "name": req_names.get(eid) or (names or {}).get(eid), "department": latest[eid].get("departmentName"),
                     "days": len(h["dates"]), "dates": sorted(h["dates"]), "kinds": [zh for zh, _ in REQUEST_KINDS if zh in h["kinds"]]})
    rows.sort(key=lambda r: (-r["days"], _who_text(r)))
    return rows


def _people_block(body: dict) -> list[dict]:
    fields = ("issueDays", "unreviewedDays", "absentDays", "lateDays", "earlyLeaveDays", "missingCheckInDays", "missingCheckOutDays", "shiftMismatchDays")
    rows = [{"account": i.get("weComAccount") or None, "name": i.get("employeeName") or None, "department": i.get("departmentName"),
             "group": i.get("attendanceGroupName"), **{f: i.get(f) or 0 for f in fields}} for i in body.get("items") or []]
    rows.sort(key=lambda r: (-r["issueDays"], _who_text(r)))
    return rows


def _shift_text(shift_id: str | None, names: dict | None) -> str:
    if shift_id is None:
        return "未指定班次"
    return (names or {}).get(shift_id) or "班次名没取到"


def _lines(block: str, rows: list[dict], group_names: dict | None, shift_names: dict | None, roster_fetched: bool, roster: dict | None) -> list[str]:
    """roster 是最近一次花名册导入；概览的无卡行不逐行带它。"""
    def line(r: dict) -> str:
        if block == "days":
            cal = "；".join(f"{e['calendar']}{'' if e['isActive'] else '（已停用）'} {e['type']} {e['description'] or ''}".strip() for e in r["calendar"] or [])
            return (f"{r['date'][5:]} 应出勤 {r['scheduled']} 人，整天旷工 {r['fullDayAbsent']} 人（{_pct(r['fullDayAbsentRate'])}"
                    f"{'，' + ratio_text(r['ratioToMedian']) if r['ratioToMedian'] else ''}），缺卡 {r['missingPunch']} 人，有打卡 {r['punched']} 人，"
                    f"无卡但有请假 / 外出 / 出差 {r['noPunchWithRequest']} 人；"
                    f"日类型 {'、'.join(f'{k} {v}' for k, v in r['dayKinds'].items())}" + (f"；日历 {cal}" if cal else "")
                    + _override_text(r)
                    + (f"；整天旷工的人如 {'、'.join(who(p['name'], p['account']) for p in r['samplePeople'])}" if r["samplePeople"] else ""))
        if block == "groups":
            o = r["offset"]
            spread = (f"首卡 {offset_range_text(o, unit=_PERSON_DAYS)}{'（' + r['offsetNote'] + '）' if r['offsetNote'] else ''}" if o
                      else r["offsetNote"] or "没有首卡样本")
            return (f"{group_text(r['groupId'], group_names)} × {_shift_text(r['shiftId'], shift_names)}：{r['people']} 人，迟到人天占比 {_pct(r['lateRate'])}，"
                    f"{spread}，工作日 0 次打卡 {r['zeroPunchPeople']} 人" + (f"；{_special_modes(r['settlementModes'])}" if _special_modes(r["settlementModes"]) else ""))
        if block == "silent":
            covered = "没取到" if r["coveredBy"] is None else "、".join(f"{c['kind']} {c['from']}–{c['to']}" for c in r["coveredBy"]) or "无"
            return (f"{_who_text(r)} · {r['department']} · {group_text(r['groupId'], group_names)} · {employment_text(r['employment'])} · "
                    f"{roster_text(r['inLatestRoster'], roster, roster_fetched)} · "
                    f"已核算 {r['calculatedDays']} 天 · {last_punch_text(r['lastPunchDate'], r['lastPunchFrom'])} · 此后异常 {r['issueDaysAfter']} 天 · 此后已通过的请假 / 出差 {covered} · {'已绑账号' if r['accountBound'] else '未绑账号'}"
                    + (f" · {_special_modes(r['settlementModes'])}" if _special_modes(r["settlementModes"]) else ""))
        if block == "boundary":
            return (f"{_who_text(r)} · {r['department']} · {group_text(r['groupId'], group_names)} · {boundary_text(r)}"
                    + (f" · 空档里{_special_modes(r['settlementModes'])}" if _special_modes(r["settlementModes"]) else ""))
        if block == "pending":
            return f"{_who_text(r)} · {r['days']} 天（{'、'.join(d[5:] for d in r['dates'])}）· {'、'.join(r['kinds'])}"
        if block == "related":
            return related_text(r)
        return f"{_who_text(r)} · {r['department']} · 异常 {r['issueDays']} 天，未复核 {r['unreviewedDays']} 天"
    return [f"  - {line(r)}" for r in rows[:_TEXT_ROWS]] or ["  - 无"]


_OVERVIEW_TYPES = (("Absent", "旷工"), ("Late", "迟到"), ("EarlyLeave", "早退"), ("MissingCheckIn", "缺上班卡"), ("MissingCheckOut", "缺下班卡"), ("ShiftMismatch", "班次与打卡不符"))


def _overview(facts: list[dict]) -> dict:
    """范围内全部已核算天的异常概况；不受各块行数上限影响。"""
    rows = [r for r in facts if _flag_names(r.get("issueFlags"))]
    by_type = {}
    for flag, zh in _OVERVIEW_TYPES:
        hit = [r for r in rows if flag in _flag_names(r.get("issueFlags"))]
        by_type[zh] = {"days": len(hit), "people": len({r["employeeId"] for r in hit})}
    return {"people": len({r["employeeId"] for r in rows}), "issueDays": len(rows),
            "correctedDays": sum(1 for r in rows if r.get("corrected")), "byType": by_type}


def _overview_text(ov: dict) -> str:
    types = "、".join(f"{zh} {v['days']} 天（{v['people']} 人）" for zh, v in ov["byType"].items())
    # 括号里只放天数；未复核按人计，单独成句，免得人与天混在一处
    unreviewed = f"其中 {ov['unreviewedEmployees']} 人还有未复核的天" if ov.get("unreviewedEmployees") is not None else "未复核人数没取到"
    return f"有异常 {ov['people']} 人、{ov['issueDays']} 天（已纠正 {ov['correctedDays']} 天）；{unreviewed}；按类型：{types}（一天可命中多种）"


def _overview_rows(block: str, rows: list[dict]) -> list[dict]:
    """概览只留做判断要的：前几个日期各列影响最大的几个组、无卡名单前几人、已知差异只给企微口径。"""
    if block == "days":
        out = []
        for r in rows[:_OVERVIEW_ROWS["days"]]:
            groups = sorted(r.get("byGroup") or [], key=lambda g: (-(g.get("fullDayAbsent") or 0), -(g.get("scheduled") or 0)))
            out.append({**r, "byGroup": [{k: v for k, v in g.items() if k != "samplePeople"} for g in groups[:_OVERVIEW_GROUPS]],
                        "byGroupMore": max(0, len(groups) - _OVERVIEW_GROUPS)})
        return out
    if block == "silent":
        return [{k: v for k, v in r.items() if k != "rosterImport"} for r in rows[:_OVERVIEW_ROWS["silent"]]]
    if block == "boundary":
        return rows[:_OVERVIEW_ROWS["boundary"]]
    if block == "related":
        return [{"id": e.get("id"), "category": e.get("category"), "authority": e.get("authority"), "status": e.get("status"),
                 "claim": first_sentence(e.get("claim") or "")} for e in rows]
    return rows[:_ROW_LIMIT]


def _offset_extremes(groups: list[dict], group_names: dict | None, shift_names: dict | None) -> str:
    """按各组首卡偏移的中间值点名最晚到、最早到的组，括号里给中间一半的范围；某一头没有就照实说没有，
    不拿 0 去点名，并列的 0 会被读成「这一组最晚 / 最早」。"""
    medians = [_median(g) for g in groups if g["offset"]]
    high, low = max(medians), min(medians)

    def named(value: float) -> str:
        hits = [g for g in groups if g["offset"] and _median(g) == value]
        return "、".join(f"{group_text(g['groupId'], group_names)} × {_shift_text(g['shiftId'], shift_names)}（{offset_range_text(g['offset'], unit=_PERSON_DAYS)}）" for g in hits)
    if high == low == 0:
        return "按各组首卡的中间值看，各组都准点"
    top = f"最晚到的是 {named(high)}" if high > 0 else "没有中间值晚到的组"
    bottom = f"最早到的是 {named(low)}" if low < 0 else "没有中间值早到的组"
    return f"按各组首卡的中间值看，{top}，{bottom}"


def _conclusion(blocks: dict, since_days: int | None, cutoff: str | None, people_total: int | None,
                group_names: dict | None, shift_names: dict | None) -> list[str]:
    parts = []
    if "days" in blocks:
        top = next(iter(blocks["days"]), None)
        if top and top["fullDayAbsent"]:
            ratio = f"，{ratio_text(top['ratioToMedian'])}" if top["ratioToMedian"] else ""
            parts.append(f"整天旷工占比最高的是 {top['date'][5:]}（{top['fullDayAbsent']}/{top['scheduled']}{ratio}）")
        else:
            parts.append("各日期都没有整天旷工")
    if "groups" in blocks and any(g["offset"] for g in blocks["groups"]):
        parts.append(_offset_extremes(blocks["groups"], group_names, shift_names))
    if "silent" in blocks:
        summary = _silent_summary(blocks["silent"], since_days, cutoff)

        def n(v):
            return "没取到" if v is None else f"{v} 人"
        head = (f"按最后打卡日从早到晚列出 {len(blocks['silent'])} 人（整周期无卡的人里没有任何解释的排最前，离职日在本周期的排在最后）；其中" if since_days is None else "")
        named = ""
        if summary["noneOfTheseNames"]:
            more = f"，另有 {summary['noneOfTheseMore']} 人" if summary["noneOfTheseMore"] else ""
            named = "：" + "、".join(summary["noneOfTheseNames"]) + more
        parts.append(f"{head}{summary['scope']} {summary['people']} 人：有已通过的请假 / 出差覆盖 {n(summary['coveredByRequests'])}、"
                     f"有全勤推定或人工核算的天 {n(summary['presumedOrManual'])}、离职日在本周期 {n(summary['leaveInPeriod'])}、都没有 {n(summary['noneOfThese'])}{named}（前三类可重叠）")
    if "boundary" in blocks:
        rows = blocks["boundary"]
        parts.append(f"入离职日在已核算范围内 {len(rows)} 人次，其中登记日与首次 / 最后打卡日之间有异常的 {sum(1 for r in rows if r['issueDaysInGap'])} 人次")
    if "pending" in blocks:
        parts.append(f"审批中单据与异常日重叠 {len(blocks['pending'])} 人")
    if "related" in blocks:
        parts.append(f"相关已知差异 {len(blocks['related'])} 条")
    if "people" in blocks:
        parts.append(f"有异常 {people_total} 人")
    return parts


async def run(api: HrcApi, token: str, arguments: dict, today: date | None = None) -> ToolOutcome:
    code = str(arguments.get("period", "")).strip()
    detail = bool(arguments.get("sections"))
    raw = arguments.get("sections") or _DEFAULT_SECTIONS
    sections = list(dict.fromkeys([raw] if isinstance(raw, str) else raw))
    unknown = [s for s in sections if s not in _SECTIONS]
    if unknown:
        return ToolOutcome(f"没有这些块：{'、'.join(map(str, unknown))}；可选 {'、'.join(_SECTIONS)}。", {"period": code}, is_error=True)
    since_days = arguments.get("silent_since_days")
    if since_days is not None and (isinstance(since_days, bool) or not isinstance(since_days, int) or since_days < 0):
        return ToolOutcome("silent_since_days 要给不小于 0 的整数天数，或者不传。", {"period": code}, is_error=True)
    try:
        period = await api.get_period(token, code)
        dept = await resolve.department(api, token, arguments["department"]) if str(arguments.get("department") or "").strip() else None
        grp = await resolve.group(api, token, arguments["group"]) if str(arguments.get("group") or "").strip() else None
    except Unauthorized:
        raise
    except ResolveError as err:
        return ToolOutcome(str(err), {"period": code}, is_error=True)
    except Forbidden:
        return ToolOutcome("没有查看周期、部门或考勤组的权限，请找管理员开通。", {"period": code}, is_error=True)
    except BackendError as err:
        if err.status == 404:
            return ToolOutcome(f"没有找到周期 {code}，请确认周期编码（如 2026-09）。", {"period": code}, is_error=True)
        return ToolOutcome(f"周期 {code} 没读到：{err.message}", {"period": code}, is_error=True)
    except httpx.HTTPError:
        return ToolOutcome("暂时连不上后端，没能读到周期信息，稍后再试。", {"period": code}, is_error=True)
    date_from, date_to = str(period["dateFrom"])[:10], str(period["dateTo"])[:10]
    dept_id, group_id = (dept or {}).get("id"), (grp or {}).get("id")
    want = set(sections)

    ((facts, facts_err), (calendars, cal_err), (groups, groups_err), (shifts, shifts_err), (pending_reqs, pending_err), (summaries, people_err),
     (employees, employees_err), (unreviewed, unreviewed_err)) = await asyncio.gather(
        attempt(api.day_facts(token, code, department_id=dept_id, group_id=group_id), "周期逐日数据") if want & _FROM_FACTS else nothing(),
        attempt(api.list_calendars(token), "节假日日历") if "days" in want else nothing(),
        attempt(api.list_groups(token), "考勤组") if want & {"days", "groups", "silent", "boundary"} else nothing(),
        attempt(api.list_shifts(token), "班次") if "groups" in want else nothing(),
        attempt(all_requests(api, token, REQUEST_KINDS, date_from, date_to, reverse("request_status", "审批中")), "单据") if "pending" in want else nothing(),
        attempt(api.list_issue_summaries(token, from_=date_from, to=date_to, department_id=dept_id, group_id=group_id, max_results=MAX_LIMIT), "异常")
        if "people" in want else nothing(),
        attempt(api.all_employees(token), "员工") if want & {"silent", "boundary"} else nothing(),
        # 概览的未复核人数取全范围：同样筛选加 Reviewed=false，一行即可，只读 totalCount
        attempt(api.list_issue_summaries(token, from_=date_from, to=date_to, department_id=dept_id, group_id=group_id, reviewed=False, max_results=1), "未复核人数")
        if want & _FROM_FACTS else nothing())
    # 日期块里有整天旷工者才为这些人的姓名取一次员工名单
    if employees is None and employees_err is None and "days" in want and facts and _any_full_absent(facts):
        employees, employees_err = await attempt(api.all_employees(token), "员工")
    names = None if employees is None else {e["id"]: e.get("name") for e in employees}
    group_names = None if groups is None else {g["id"]: g.get("name") for g in groups}
    shift_names = None if shifts is None else {s["id"]: s.get("name") for s in shifts}
    free_shifts = {s["id"] for s in shifts or [] if label("shift_type", s.get("type")) == _FREE}
    flex_shifts = {s["id"] for s in shifts or [] if label("shift_type", s.get("type")) == _FLEX}

    unavailable: dict[str, str] = {}
    if want & _FROM_FACTS and not facts_err:
        if "days" in want and cal_err:
            unavailable["days.calendar"] = cal_err
        if "days" in want and groups_err:
            unavailable["days.names"] = groups_err
        if "groups" in want and (groups_err or shifts_err):
            unavailable["groups.names"] = groups_err or shifts_err
        if "silent" in want and groups_err:
            unavailable["silent.names"] = groups_err
        if "boundary" in want and groups_err:
            unavailable["boundary.names"] = groups_err
        if "days" in want and employees_err and _any_full_absent(facts):
            unavailable["days.employeeNames"] = employees_err
    blocks: dict[str, list[dict]] = {}
    for block in sections:
        if block in _FROM_FACTS and facts_err:
            unavailable[block] = facts_err
        elif block == "days":
            blocks[block] = _days_block(facts, calendars, group_names, names)
        elif block == "groups":
            blocks[block] = _groups_block(facts, group_names, shift_names, free_shifts, flex_shifts)
        elif block == "silent":
            blocks[block] = await _silent_block(api, token, facts, since_days, date_from, date_to, group_names, employees, employees_err, unavailable)
        elif block == "boundary" and employees_err:
            unavailable[block] = employees_err
        elif block == "boundary":
            blocks[block] = _boundary_block(facts, date_from, group_names, employees)
        elif block == "pending" and pending_err:
            unavailable[block] = pending_err
        elif block == "pending":
            blocks[block] = _pending_block(facts, pending_reqs, names)
        elif block == "related" and KNOWLEDGE is None:
            unavailable[block] = "已知差异知识库没有装载"
        elif block == "related":
            flags = set().union(*(_flag_names(r.get("issueFlags")) for r in facts))
            blocks[block] = related_entries(KNOWLEDGE, flags, date_from, date_to)
        elif block == "people" and people_err:
            unavailable[block] = people_err
        elif block == "people":
            blocks[block] = _people_block(summaries)

    echo = f"{code}（{date_from} 至 {date_to}）" + (f"部门「{dept['path']}」（含下级）" if dept else "") + (f"考勤组「{grp.get('name')}」" if grp else "") + "的异常取证数据"
    if not blocks:
        reasons = "；".join(f"{_SECTIONS.get(k, k)}：{v}" for k, v in unavailable.items())
        return ToolOutcome(f"{echo}没取到：{reasons}。稍后再试。", {"period": code, "dateFrom": date_from, "dateTo": date_to, "unavailable": unavailable}, is_error=True)

    people_total = (summaries or {}).get("totalCount", len(blocks.get("people", [])))
    _, cutoff = _silent_candidates(facts or [], since_days)
    overview = _overview(facts) if facts is not None else None
    if overview is not None:
        overview["unreviewedEmployees"] = None if unreviewed_err or unreviewed is None else unreviewed.get("totalCount", 0)
    silent_summary = _silent_summary(blocks["silent"], since_days, cutoff) if "silent" in blocks else None
    if silent_summary is not None and not detail and blocks["silent"]:
        silent_summary = {**silent_summary, "rosterImport": blocks["silent"][0].get("rosterImport")}
    completeness = data_completeness(period, today)

    parts = _conclusion(blocks, since_days, cutoff, people_total, group_names, shift_names)
    failed = [_SECTIONS.get(k, k) for k in unavailable if "." not in k]
    empty = "这个范围里还没有已核算的天。" if facts == [] else ""
    if overview and overview["issueDays"]:
        parts.insert(0, _overview_text(overview))
    conclusion = empty + "；".join(parts) + "。" + (f"{'、'.join(failed)}没取到。" if failed else "")
    roster = blocks["silent"][0]["rosterImport"] if blocks.get("silent") else None
    # 回显标出概览：客户端缓存的旧 schema 丢了 sections 时，模型从这里看得出点名没生效
    echo_text = echo + ("" if detail else "（概览）")

    def result(shown: dict[str, list[dict]]) -> tuple[str, dict]:
        """shown 是各块放进结构化的行；文字依据列的就是其中前几行，没列全的行数跟着它算。"""
        truncated = {k: extra for k, rows in blocks.items() if (extra := (people_total if k == "people" else len(rows)) - len(shown[k])) > 0}
        structured = {"period": code, "dateFrom": date_from, "dateTo": date_to, "detail": detail, "overview": overview, "dataCompleteness": completeness,
                      # 没要或没取到的块是 None，空列表只表示取到了、确实没有
                      **{k: shown[k] if k in shown else None for k in _SECTIONS},
                      "silentSummary": silent_summary,
                      "unavailable": unavailable, "truncated": truncated}
        basis = ["只含已核算的天；排序用到的统计只用于排序，没有据此筛掉任何行。"]
        if note := completeness_text(completeness):
            basis.append(note)
        for block in sections:
            if block in blocks:
                total = people_total if block == "people" else len(blocks[block])
                basis.append(f"{_SECTIONS[block]}（共 {total} 行，前 {min(_TEXT_ROWS, len(shown[block]))} 行）：")
                basis += _lines(block, shown[block], group_names, shift_names, "silent.rosterImport" not in unavailable, roster) if shown[block] or not total else []
                if block in truncated:
                    # 概览没列全时点名这一块就能取全部；点名后仍超上限或预算才需要缩小范围
                    basis.append(f"  另有 {truncated[block]} 行，" + ("按 department / group 缩小范围可看全。" if detail else "按 sections 点名这一块可取全部行。"))
            elif block in unavailable:
                basis.append(f"{_SECTIONS[block]}没取到：{unavailable[block]}")
        basis += [f"{_SECTIONS[k.split('.')[0]]}的{_FIELDS.get(k) or _FIELDS[k.split('.')[1]]}没取到：{v}" for k, v in unavailable.items() if "." in k]
        return four_parts(echo_text, conclusion, "\n".join(basis), _NEXT), structured

    shown = {k: (_overview_rows(k, rows) if not detail else rows[:_ROW_LIMIT]) for k, rows in blocks.items()}
    while True:
        text, structured = result(shown)
        over = len(text) + len(json.dumps(structured, ensure_ascii=False)) - _RESULT_BUDGET
        if over <= 0 or not any(shown.values()):
            return ToolOutcome(text, structured)
        shown = _trim(shown, over + _BUDGET_SLACK)


def _trim(shown: dict[str, list[dict]], over: int) -> dict[str, list[dict]]:
    """超出单次结果预算时按块的先后从后往前减行：先把各块减到文字依据列的行数，还不够再往下减；日期块最后减。"""
    shown = {k: list(v) for k, v in shown.items()}
    for floor in (_TEXT_ROWS, 0):
        for block in _TRIM_ORDER:
            rows = shown.get(block) or []
            while over > 0 and len(rows) > floor:
                over -= len(json.dumps(rows.pop(), ensure_ascii=False)) + 2
            if over <= 0:
                return shown
    return shown


SPEC = ToolSpec(name="hrc_get_anomaly_landscape", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Periods", handler=run)
