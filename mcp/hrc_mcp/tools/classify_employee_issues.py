from datetime import datetime, timezone

from ..backend import BackendError, Forbidden, HrcApi
from ..changes.resolve import ResolveError
from ..changes.resolve import employee as resolve_employee
from ..days import has, is_confirmed, is_corrected, makeup_deadline
from ..labels import label
from ..text import four_parts
from ..periods import stale_note
from . import ToolOutcome, ToolSpec
from .employee_period import _no_punch_paragraph
from .evidence_common import who
from .find_employee import _account

DESCRIPTION = (
    "某人某月异常的处理归类：缺卡落在哪一段、迟到有没有折算成旷工、旷工是无卡无假还是申请没过，"
    "并按补卡时限分出还能补的、已过期的、没设时限一直可补的、以及不该补卡而该改配置的。"
    "它只按处理方式归类，不找配置或数据上的原因；HR 要找原因、怀疑配置或数据有问题时不要用它，用 hrc_get_employee_evidence（查分错组、班次时刻、日历、离职没登记等）。"
    "问全公司这个月哪些人有异常用 hrc_list_period_issues；问此人某一天为什么这么判用 hrc_explain_day；"
    "只要结果数字用 hrc_get_employee_period。"
)

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "employee": {"type": "string", "description": "姓名或企微账号"},
        "period": {"type": "string", "description": "周期编码，如 2026-08"},
    },
    "required": ["employee", "period"],
}

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "outcome": {"type": "string"},
        "employee": {"type": "object"},
        "period": {"type": "string"},
        "overview": {"type": "object"},
        "causes": {"type": "object"},
        "triage": {"type": "object"},
    },
}

OVERLAP_NOTE = "一天可命中多种，各类之和会大于总天数"
NO_CAUSE_NOTE = "\n这里只按处理方式归类，不分析原因。"
NO_ISSUE_ACCESS = "（本账号没有读异常清单的权限，补卡时限略）"


def _mmdd_join(dates) -> str:
    return "、".join(d[5:] for d in sorted(dates))


def _overview(days: list[dict]) -> dict:
    issue_days = [d for d in days if d.get("issueFlags")]
    corrected = sum(1 for d in issue_days if is_corrected(d))
    confirmed = sum(1 for d in issue_days if is_confirmed(d))
    return {
        "issueDays": len(issue_days),
        "correctedDays": corrected,
        "confirmedDays": confirmed,
        "reviewedDays": corrected + confirmed,
        "unreviewedDays": len(issue_days) - corrected - confirmed,
        "absentDays": sum(1 for d in days if has(d.get("issueFlags"), "Absent")),
        "lateDays": sum(1 for d in days if has(d.get("issueFlags"), "Late")),
        "earlyLeaveDays": sum(1 for d in days if has(d.get("issueFlags"), "EarlyLeave")),
        "missingCheckInDays": sum(1 for d in days if has(d.get("issueFlags"), "MissingCheckIn")),
        "missingCheckOutDays": sum(1 for d in days if has(d.get("issueFlags"), "MissingCheckOut")),
        "shiftMismatchDays": sum(1 for d in days if has(d.get("issueFlags"), "ShiftMismatch")),
    }


def _overview_text(ov: dict) -> str:
    return (
        f"异常 {ov['issueDays']} 天（已纠正 {ov['correctedDays']}、确认无误 {ov['confirmedDays']}、未复核 {ov['unreviewedDays']}）；"
        f"旷工 {ov['absentDays']} 天、迟到 {ov['lateDays']} 天、早退 {ov['earlyLeaveDays']} 天、"
        f"缺上班卡 {ov['missingCheckInDays']} 天、缺下班卡 {ov['missingCheckOutDays']} 天。{OVERLAP_NOTE}。"
    )


def _analyze_missing_punch(days: list[dict]) -> dict | None:
    # 位置按段 index 排序后从 1 数，不看打卡字段是否为空——多段班里某一段本就不需要打卡时，flags 不会置位
    by_pos: dict[int, dict[str, set]] = {}
    for day in days:
        segs = sorted(day.get("segments") or [], key=lambda s: s.get("index", 0))
        for pos, seg in enumerate(segs, start=1):
            seg_flags = seg.get("flags")
            missing_in = has(seg_flags, "MissingCheckIn")
            missing_out = has(seg_flags, "MissingCheckOut")
            if not (missing_in or missing_out):
                continue
            slot = by_pos.setdefault(pos, {"checkIn": set(), "checkOut": set()})
            if missing_in:
                slot["checkIn"].add(day["date"])
            if missing_out:
                slot["checkOut"].add(day["date"])
    if not by_pos:
        return None

    by_date = {d["date"]: d for d in days}
    affected_dates = sorted({dt for slot in by_pos.values() for dt in slot["checkIn"] | slot["checkOut"]})
    positions = set(by_pos)
    all_on_one = None
    if len(positions) == 1 and all(len(by_date[dt].get("segments") or []) >= 2 for dt in affected_dates):
        all_on_one = next(iter(positions))

    by_segment = [
        {"position": pos, "checkIn": len(slot["checkIn"]), "checkOut": len(slot["checkOut"]),
         "dates": sorted(slot["checkIn"] | slot["checkOut"])}
        for pos, slot in sorted(by_pos.items())
    ]
    return {"totalDays": len(affected_dates), "byPosition": by_pos, "bySegment": by_segment,
            "allOnOneSegment": all_on_one, "affectedDates": affected_dates}


def _missing_punch_text(mp: dict | None) -> str | None:
    if mp is None:
        return None
    parts = []
    for pos, slot in sorted(mp["byPosition"].items()):
        if slot["checkIn"]:
            parts.append(f"第 {pos} 段缺上班卡 {len(slot['checkIn'])} 天（{_mmdd_join(slot['checkIn'])}）")
        if slot["checkOut"]:
            parts.append(f"第 {pos} 段缺下班卡 {len(slot['checkOut'])} 天（{_mmdd_join(slot['checkOut'])}）")
    line = f"缺卡 {mp['totalDays']} 天：" + "，".join(parts) + "。"
    if mp["allOnOneSegment"] is not None:
        line += (f" 全部落在第 {mp['allOnOneSegment']} 段。这是多段班按段判的结果，不一定是漏打卡；"
                 "若这个岗位实际不需要打这次卡，该改的是班次段数，不是逐天补卡。")
    return line


def _analyze_late(days: list[dict]) -> dict:
    late_dates = []
    folded = []
    for day in days:
        segs = day.get("segments") or []
        if not any((s.get("arrivalDelayMinutes") or 0) > 0 for s in segs):
            continue
        late_dates.append(day["date"])
        folded_delay = sum(s.get("arrivalDelayMinutes") or 0 for s in segs
                           if s.get("lateFoldedIntoAbsence") and (s.get("arrivalDelayMinutes") or 0) > 0)
        if folded_delay:
            folded.append({"date": day["date"], "delayMinutes": folded_delay})
    return {"days": len(late_dates), "folded": folded}


def _late_text(late: dict) -> str | None:
    if not late["days"]:
        return None
    if late["folded"]:
        items = "、".join(f"{d['date'][5:]}：晚 {d['delayMinutes']} 分" for d in late["folded"])
        return f"到岗晚的 {late['days']} 天里，{len(late['folded'])} 天已整段折算为旷工（{items}）。"
    return f"到岗晚的 {late['days']} 天，都没有折算为旷工。"


_ABSENCE_LABELS = [("noPunchNoRequest", "全天无卡无假"), ("folded", "折算而来"),
                   ("requestNotApproved", "申请未通过"), ("other", "其它")]


def _analyze_absence(days: list[dict]) -> dict:
    result: dict[str, list[str]] = {key: [] for key, _ in _ABSENCE_LABELS}
    for day in days:
        if not (day.get("absentMinutes") or 0) > 0:
            continue
        punches = day.get("punches") or []
        requests = day.get("requestDetails") or []
        approved = [r for r in requests if r.get("status") in (0, "Approved")]
        not_approved = [r for r in requests if r.get("status") not in (0, "Approved")]
        segs = day.get("segments") or []
        folded = any(s.get("lateFoldedIntoAbsence") or s.get("earlyLeaveFoldedIntoAbsence") for s in segs)
        if not punches and not approved:
            result["noPunchNoRequest"].append(day["date"])
        elif folded:
            result["folded"].append(day["date"])
        elif not_approved:
            result["requestNotApproved"].append(day["date"])
        else:
            result["other"].append(day["date"])
    return result


def _absence_text(absence: dict) -> str | None:
    parts = [f"{zh} {len(absence[key])} 天（{_mmdd_join(absence[key])}）" for key, zh in _ABSENCE_LABELS if absence[key]]
    if not parts:
        return None
    total = sum(len(v) for v in absence.values())
    return f"旷工 {total} 天：" + "、".join(parts) + "。"


def _analyze_warnings(days: list[dict]) -> dict[str, list[str]]:
    result: dict[str, list[str]] = {}
    for day in days:
        for w in day.get("warnings") or []:
            zh = label("calc_warning", w)
            result.setdefault(zh, []).append(day["date"])
    return result


def _warnings_text(warnings: dict[str, list[str]]) -> str | None:
    if not warnings:
        return None
    return "；".join(f"{zh}：{len(dates)} 天（{_mmdd_join(dates)}）" for zh, dates in warnings.items()) + "。"


async def _build_triage(api: HrcApi, token: str, employee_id: str, from_: str | None, to: str | None,
                        now: datetime, config_not_makeup_dates: list[str]) -> dict:
    config_group = [{"date": d} for d in config_not_makeup_dates]
    if not from_ or not to:
        return {"open": [], "expired": [], "noDeadline": [], "reviewed": [], "confirmed": [],
                "configNotMakeup": config_group, "unavailable": None}
    try:
        body = await api.list_issues(token, from_=from_, to=to, employee_id=employee_id)
    except Forbidden:
        return {"open": [], "expired": [], "noDeadline": [], "reviewed": [], "confirmed": [],
                "configNotMakeup": config_group, "unavailable": NO_ISSUE_ACCESS}

    groups: dict[str, list[dict]] = {"open": [], "expired": [], "noDeadline": [], "reviewed": [], "confirmed": []}
    kind_to_group = {"open": "open", "expired": "expired", "none": "noDeadline"}
    for item in body.get("items") or []:
        if item.get("reviewed"):
            confirmed = label("review_kind", item.get("reviewKind")) == "确认无误"
            groups["confirmed" if confirmed else "reviewed"].append({"date": item["date"]})
            continue
        kind, text = makeup_deadline(item.get("makeupDeadlineUtc"), now)
        groups[kind_to_group[kind]].append({"date": item["date"], "deadline": text})
    return {**groups, "configNotMakeup": config_group, "unavailable": None}


def _triage_text(triage: dict) -> str:
    if triage["unavailable"]:
        return triage["unavailable"]
    lines = []
    if triage["reviewed"]:
        lines.append(f"已处理（有生效纠正）：{len(triage['reviewed'])} 天（{_mmdd_join(d['date'] for d in triage['reviewed'])}）")
    if triage["confirmed"]:
        lines.append(f"确认无误：{len(triage['confirmed'])} 天（{_mmdd_join(d['date'] for d in triage['confirmed'])}）")
    if triage["open"]:
        items = "、".join(f"{d['date'][5:]} {d['deadline']}" for d in triage["open"])
        lines.append(f"还在补卡时限内：{len(triage['open'])} 天（{items}）")
    if triage["expired"]:
        items = "、".join(f"{d['date'][5:]} {d['deadline']}" for d in triage["expired"])
        lines.append(f"已过补卡时限：{len(triage['expired'])} 天（{items}）")
    if triage["noDeadline"]:
        lines.append(f"未设补卡时限，一直可补：{len(triage['noDeadline'])} 天（{_mmdd_join(d['date'] for d in triage['noDeadline'])}）")
    if triage["configNotMakeup"]:
        lines.append(f"不该走补卡、该改配置：{len(triage['configNotMakeup'])} 天（{_mmdd_join(d['date'] for d in triage['configNotMakeup'])}）")
    return ("；".join(lines) + "。") if lines else "没有异常日需要分流。"


async def run(api: HrcApi, token: str, arguments: dict, now: datetime | None = None) -> ToolOutcome:
    now = now or datetime.now(timezone.utc)
    query = str(arguments.get("employee", "")).strip()
    period = str(arguments.get("period", "")).strip()
    try:
        emp = await resolve_employee(api, token, query)
    except ResolveError as err:
        return ToolOutcome(str(err), {"outcome": "unresolved"}, is_error=True)

    try:
        view = await api.get_employee_period(token, period, emp["id"])
    except BackendError as err:
        if err.status == 404:
            return ToolOutcome(f"{period} 里没有这个人的排班或周期不存在", {"outcome": "not_found"}, is_error=True)
        return ToolOutcome(f"查询没有完成：{err.message}", {"outcome": "error"}, is_error=True)

    summary = view.get("summary") or {}
    days = view.get("days") or []
    employment = view.get("employment") or {}
    account = _account(emp)
    department = summary.get("departmentName") or "无部门"
    group = summary.get("attendanceGroupName") or "无考勤组"
    employee_entry = {"employeeId": emp.get("id"), "name": emp.get("name"), "account": account,
                      "department": department, "attendanceGroup": group}
    echo = f"{who(emp.get('name'), account)} / {department} / {group} / {period}"

    # 核算方式取自汇总行，组刚改过方式而没重算时它也是旧的，所以三个分支都要带过时提示
    note = await stale_note(api, token, period)
    stale = ("\n" + note) if note else ""
    settlement_label = label("settlement_mode", summary.get("settlementMode"))
    if settlement_label == "人工核算":
        conclusion = "这个人这个月是人工核算，没有异常可分析。" + stale
        structured = {"outcome": "manual_settlement", "staleNote": note, "employee": employee_entry, "period": period}
        return ToolOutcome(four_parts(echo, conclusion, "人工核算不产生异常判定。", "不需要处理。"), structured)
    if settlement_label == "全勤推定":
        conclusion = (f"这个人这个月是全勤推定：应出勤 {summary.get('scheduledDays')} 天、实际出勤 {summary.get('actualWorkDays')} 天，"
                      f"请假 {summary.get('leaveDays')} 天。" + stale)
        structured = {"outcome": "presumed_present", "staleNote": note, "employee": employee_entry, "period": period}
        return ToolOutcome(four_parts(echo, conclusion, "全勤推定的组工作日不看打卡，不判迟到、早退、缺卡、旷工；请假外出出差只统计，不扣实际出勤。",
                                      "不需要处理；数字不对先查该组的排班模式和假勤记录。"), structured)

    overview = _overview(days)
    conclusion = _overview_text(overview)

    mp = _analyze_missing_punch(days)
    late = _analyze_late(days)
    absence = _analyze_absence(days)
    no_punch_text = _no_punch_paragraph(days, employment)
    warnings = _analyze_warnings(days)

    causes_lines = [text for text in (
        _missing_punch_text(mp), _late_text(late), _absence_text(absence), no_punch_text, _warnings_text(warnings),
    ) if text]
    basis = "\n".join(causes_lines) if causes_lines else "没有可归类的异常。"

    config_not_makeup_dates = mp["affectedDates"] if mp and mp["allOnOneSegment"] is not None else []
    period_info = view.get("period") or {}
    triage = await _build_triage(api, token, emp["id"], period_info.get("dateFrom"), period_info.get("dateTo"),
                                 now, config_not_makeup_dates)
    next_step = _triage_text(triage)

    conclusion += NO_CAUSE_NOTE + stale

    structured = {
        "outcome": "ok",
        "staleNote": note,
        "employee": employee_entry,
        "period": period,
        "overview": overview,
        "causes": {
            "missingPunch": {"bySegment": mp["bySegment"] if mp else [], "allOnOneSegment": mp["allOnOneSegment"] if mp else None},
            "late": late,
            "absence": absence,
            "wholeMonthNoPunch": no_punch_text is not None,
            "warnings": warnings,
        },
        "triage": triage,
    }
    return ToolOutcome(four_parts(echo, conclusion, basis, next_step), structured)


SPEC = ToolSpec(
    name="hrc_classify_employee_issues",
    description=DESCRIPTION,
    input_schema=INPUT_SCHEMA,
    output_schema=OUTPUT_SCHEMA,
    permission="Attendance.Calculation",
    handler=run,
)
