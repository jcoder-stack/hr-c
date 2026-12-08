from datetime import date as date_cls

from ..backend import BackendError, Forbidden, HrcApi
from ..changes.resolve import ResolveError
from ..changes.resolve import employee as resolve_employee
from ..config_text import hm, ladder
from ..days import (active_confirmation, applied_requests, clerk_correction, clock, corrected_from, day_state, flags, has, is_active_correction, is_confirm_correction, is_corrected,
                    minutes, review_state, segment_lines, weekday)
from ..labels import label
from ..schedule_source import CLERK_SCHEDULE, OVERRIDE_NOTE, OVERRIDES, clerk_scheduled, schedule_sources
from ..requests_check import annotation, describe_adjustment, fragmented_only, kind_text
from ..text import CONFIRM_HINT, four_parts
from ..periods import local_date, stale_note
from . import ToolOutcome, ToolSpec
from .find_employee import _account

DESCRIPTION = (
    "某人某天为什么这么判：把段级的应到应走、实际打卡、折算前后的分钟数、采用的申请、告警，"
    "以及这天生效的考勤组阈值与班次容差讲成结论。"
    "问某个月的整体结果用 hrc_get_employee_period；问某个月的异常归类与补卡时限用 hrc_classify_employee_issues；"
    "问和外部数字为什么不一样用 hrc_reconcile_metrics 的单个数字写法。"
)

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "employee": {"type": "string", "description": "姓名或企微账号"},
        "date": {"type": "string", "description": "YYYY-MM-DD"},
    },
    "required": ["employee", "date"],
}

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "outcome": {"type": "string"},
        "employee": {"type": "object"},
        "date": {"type": "string"},
        "weekday": {"type": "string"},
        "state": {"type": "string"},
        "shift": {"type": ["string", "null"]},
        "verdict": {"type": "object"},
        "segments": {"type": "array", "items": {"type": "object"}},
        "punches": {"type": "array", "items": {"type": "object"}},
        "requests": {"type": "array", "items": {"type": "object"}},
        "applied": {"type": "array", "items": {"type": "string"}},
        "adjustments": {"type": "array", "items": {"type": "object"}, "description": "这天被申请口径折算或时刻零碎的单：班内时长、系统计入时长与原因"},
        "warnings": {"type": "array", "items": {"type": "string"}},
        "config": {"type": "object"},
        "scheduleSource": {"type": ["string", "null"], "description": "这天的排班由什么决定：员工 / 考勤组排班覆盖（例外排班）、节假日日历、考勤组排班规律；没取到或没有排班为 null"},
    },
}

# 未到核算时点 / 打卡数据未导入 / 核算失败 / 周期已封账 各自的动作不同，其余（未核算）是重算
_PENDING_NEXT = {
    1: "等排班窗口结束后自动核算。", "NotEnded": "等排班窗口结束后自动核算。",
    5: "先导入覆盖这天的打卡。", "NoPunchData": "先导入覆盖这天的打卡。",
    3: "看告警并重算这个月（hrc_recalculate）。", "Failed": "看告警并重算这个月（hrc_recalculate）。",
    2: "周期已封账，这天已定格；要改须先在 HR.C 界面重开周期。", "Closed": "周期已封账，这天已定格；要改须先在 HR.C 界面重开周期。",
}
_PENDING_NEXT_DEFAULT = "重算这个月（hrc_recalculate）。"

ADJUSTED_NEXT = "这张单在本周期还有哪些天被折算或时刻零碎 → hrc_list_employee_records。"
NORMAL_NEXT = "不需要处理。"
ABSENT_NEXT = "如果这天实际有请假没登记，要补假：用 hrc_preview_change 的 correction_add_request 先预览，不是人工改数。"
FOLDED_ABSENT_NEXT = ABSENT_NEXT + "这天的旷工是迟到 / 早退整段折算来的，判罚口径若不对，改考勤组的折算阶梯（hrc_preview_change attendance_group_update）。"
MISSING_PUNCH_NEXT = "补卡时限与是否还能补看 hrc_classify_employee_issues；确实打了卡但没导入，先重导打卡。"
CORRECTED_NEXT = "纠正记录只能作废不能改；要撤回，用 hrc_preview_change 的 correction_revoke 先预览。"
CONFIRMED_NEXT = "确认无误不改数字；要撤回，用 hrc_preview_change 的 correction_revoke 先预览，这天回到未复核。"
CLERK_NEXT = "这天的数字是文员表那一格；要改回系统算的，在 HR.C 的一线人员对账里解除「以文员为准」，不用 hrc_preview_change。"
NO_CONFIG_ACCESS = "（本账号没有读考勤组 / 班次配置的权限，阈值略）"
NO_CONFIG_RESOLVED = "（这天没有解析到考勤组，阈值略）"


def _is_workday(day: dict) -> bool:
    return day.get("kind") in (0, "ScheduledWorkday")


def _missing_segment_text(name: str, segs: list[dict], field: str) -> str:
    idx = next((i for i, s in enumerate(segs, start=1) if s.get(field) is None), None)
    return f"{name}（第 {idx} 段）" if idx and len(segs) > 1 else name


def _punch_line(p: dict) -> str:
    text = f"打卡 {clock(p.get('atLocal'))} {label('punch_source', p.get('source'))}"
    mark = label("wecom_mark", p.get("weComMark"))
    if mark:
        text += f"（{mark}）"
    if p.get("voided"):
        text += "，已作废"
    if p.get("superseded"):
        text += "，被校准卡取代"
    return text


def _request_line(d: dict) -> str:
    kind_text = label("request_kind", d.get("kind"))
    if d.get("leaveType") is not None:
        kind_text += f"（{label('leave_type', d.get('leaveType'))}）"
    status = d.get("status")
    line = f"{kind_text} {d.get('dateFrom')}~{d.get('dateTo')} {d.get('statedText') or ''}：{label('request_status', status)}"
    if d.get("manual"):
        line += "（HR 补的单）"
    if status not in (0, "Approved") and d.get("approvalComment"):
        line += f"——{d['approvalComment']}"
    return line


def _fold_bits(segs: list[dict]) -> list[str]:
    """迟到 / 早退整段折算为旷工的各段说明；空表示这天没有折算。"""
    bits = []
    for s in segs:
        delay = s.get("arrivalDelayMinutes") or 0
        if s.get("lateFoldedIntoAbsence") and delay:
            bits.append(f"迟到 {delay} 分已整段折算为旷工")
        advance = s.get("departureAdvanceMinutes") or 0
        if s.get("earlyLeaveFoldedIntoAbsence") and advance:
            bits.append(f"早退 {advance} 分已整段折算为旷工")
    return bits


def _issue_conclusion(day: dict) -> tuple[str, bool, bool]:
    """把 issueFlags 拼成一句结论；同时告诉调用方这天缺卡还是旷工，用来挑 ④ 的动作。"""
    issue_flags = day.get("issueFlags")
    segs = sorted(day.get("segments") or [], key=lambda s: s.get("index", 0))
    absent = has(issue_flags, "Absent")
    missing = has(issue_flags, "MissingCheckIn") or has(issue_flags, "MissingCheckOut")

    bits = []
    if has(issue_flags, "ShiftMismatch"):
        raw = corrected_from(day)
        bits.append(f"排的班与实际打卡对不上，待处理：这一天整天不计出勤、工时、请假、外出、出差，判罚也挂起{f'（按排班原算 {raw}）' if raw else ''}，改排班或确认无误后计入")
    if has(issue_flags, "MissingCheckIn"):
        bits.append(_missing_segment_text("缺上班卡", segs, "checkInLocal"))
    if has(issue_flags, "MissingCheckOut"):
        bits.append(_missing_segment_text("缺下班卡", segs, "checkOutLocal"))
    if absent:
        bits.append(f"旷工 {minutes(day.get('absentMinutes'))}")
    if has(issue_flags, "Late") and not absent:
        bits.append(f"迟到 {minutes(day.get('lateMinutes'))}")
    if has(issue_flags, "EarlyLeave") and not absent:
        bits.append(f"早退 {minutes(day.get('earlyLeaveMinutes'))}")
    text = "；".join(bits)

    fold_bits = _fold_bits(segs)
    if fold_bits:
        text += " —— " + "；".join(fold_bits)

    return text + "。", missing, absent


def confirmation_facts(day: dict) -> tuple[str, str] | None:
    """这天确认无误的事实，供各工具自己措辞：("active", 确认人与日期) 或 ("stale", 失效理由)；没有就是 None。"""
    active = active_confirmation(day)
    if active:
        return "active", "，".join(x for x in (active.get("creatorName"), local_date(active.get("creationTime"))) if x)
    # 系统撤销的确认（revokedBy 为空）说明判定变过；人工撤销是 HR 自己的决定，不必再提
    stale = [c for c in day.get("corrections") or []
             if is_confirm_correction(c) and not is_active_correction(c) and not c.get("revokedBy") and c.get("revokedReason")]
    if stale:
        return "stale", max(stale, key=lambda c: c.get("creationTime") or "")["revokedReason"]
    return None


def _confirmation_note(day: dict) -> str | None:
    facts = confirmation_facts(day)
    if facts is None:
        return None
    kind, detail = facts
    return f"已确认无误（{detail}）。" if kind == "active" else f"这天之前的确认无误已失效：{detail}。"


def _corrected_conclusion(day: dict) -> str:
    corrections = day.get("corrections") or []
    active = next((c for c in corrections if is_active_correction(c) and not is_confirm_correction(c)), corrections[0] if corrections else None)
    detail = (active or {}).get("detail") or "已纠正"

    def _describe(flag_list: list[str], mins) -> str:
        return f"{'、'.join(flag_list)} {minutes(mins)}" if flag_list else "正常"

    effective = _describe(flags(day.get("issueFlags")), day.get("absentMinutes"))
    raw = day.get("rawFigures") or {}
    raw_desc = _describe(flags(raw.get("issueFlags")), raw.get("absentMinutes"))
    return f"这天套用了人工纠正（{detail}），生效结果 {effective}；原算 {raw_desc}。"


def _clerk_conclusion(day: dict, clerk: dict) -> str:
    """这天以文员表为准：采用的工时、加班、请假、旷工，与系统原算的对照。"""
    parts = [f"工时 {minutes(day.get('totalWorkMinutes'))}"]
    if (day.get("overtimeMinutes") or 0) > 0:
        parts.append(f"加班 {round(day['overtimeMinutes'] / 60, 2):g} 小时")
    if (day.get("leaveMinutes") or 0) > 0:
        parts.append(f"请假 {minutes(day['leaveMinutes'])}")
    if (day.get("absentMinutes") or 0) > 0:
        parts.append(f"旷工 {minutes(day['absentMinutes'])}")
    text = f"这天以文员表为准（{clerk.get('detail') or '已按文员那一格算'}），采用{'、'.join(parts)}。"
    raw = day.get("rawFigures") or {}
    raw_flags = flags(raw.get("issueFlags"))
    if raw_flags or raw.get("absentMinutes"):
        text += f"系统原算：{'、'.join(raw_flags) or '正常'}" + (f"，旷工 {minutes(raw.get('absentMinutes'))}" if raw.get("absentMinutes") else "") + "。"
    return text


def _group_text(g: dict) -> str:
    late = ladder(g.get("lateAbsenceGraceMinutes"), g.get("lateAbsenceStepMinutes")).replace("宽限", "迟到宽限", 1)
    early = ladder(g.get("earlyLeaveAbsenceGraceMinutes"), g.get("earlyLeaveAbsenceStepMinutes"))
    makeup = f"补卡时限 {g['makeupDeadlineHours']} 小时" if g.get("makeupDeadlineHours") is not None else "未设补卡时限"
    text = f"考勤组「{g.get('name')}」：迟到折算旷工 {late}；早退折算旷工 {early}；{makeup}"
    if g.get("generateIssues") is False:
        text += "；该组不判罚"
    return text


def _shift_text(s: dict) -> str:
    text = f"班次「{s.get('name')}」（{label('shift_type', s.get('type'))}）：迟到容差 {s.get('lateToleranceMinutes')} 分、早退容差 {s.get('earlyLeaveToleranceMinutes')} 分"
    if s.get("flexInStart"):
        text += f"；弹性到岗 {hm(s.get('flexInStart'))}–{hm(s.get('flexInEnd'))}"
    segs = s.get("segments") or []
    if segs:
        unique = {(x.get("start"), x.get("end")) for x in segs}
        if len(unique) == 1:
            start, end = next(iter(unique))
            text += f"；打卡段 {hm(start)}–{hm(end)} ×{len(segs)}"
        else:
            text += "；打卡段 " + "、".join(f"{hm(x.get('start'))}–{hm(x.get('end'))}" for x in segs)
    return text


async def _config_section(api: HrcApi, token: str, employee_id: str, date: str) -> tuple[dict | None, dict | None, str | None]:
    try:
        schedule = await api.resolve_schedule(token, employee_id, date)
    except Forbidden:
        return None, None, NO_CONFIG_ACCESS
    if not schedule or not schedule.get("attendanceGroupId"):
        return None, None, NO_CONFIG_RESOLVED
    try:
        group = await api.get_group(token, schedule["attendanceGroupId"])
        shift = await api.get_shift(token, schedule["shiftId"]) if schedule.get("shiftId") else None
    except Forbidden:
        return None, None, NO_CONFIG_ACCESS
    return group, shift, None


def _pending_next(reason) -> str:
    return _PENDING_NEXT.get(reason, _PENDING_NEXT_DEFAULT)


def conclusion_for(day: dict) -> str:
    """把非工作日 / 未核算 / 已纠正 / 正常 / 有异常五种情形拼成一句结论；「对数字」单个数字写法的
    DayStatus 分支复用这句话，避免第二份措辞。以文员为准的天各分支都先说这一点。"""
    clerk = clerk_correction(day)
    if clerk:
        return _clerk_conclusion(day, clerk)
    if not _is_workday(day):
        text = f"这天是{label('day_kind', day.get('kind'))}，不判考勤。"
        if day.get("punches"):
            text += f" 有 {len(day['punches'])} 张打卡，不影响判定。"
        return text
    if label("settlement_mode", day.get("settlementMode")) == "全勤推定":
        text = "全勤推定：这一天不看打卡，按出勤算。"
        if day.get("requests"):
            text += f" 当天有 {'、'.join(applied_requests(day['requests']))}。"
        return text
    if not day.get("calculated"):
        return f"这天还没有核算结果：{label('calculated_reason', day.get('calculatedReason'))}。"
    if day.get("correctionId"):
        return _corrected_conclusion(day)
    if not flags(day.get("issueFlags")) and not (day.get("absentMinutes") or 0):
        if day.get("requests"):
            return f"正常；当天有 {'、'.join(applied_requests(day['requests']))}。"
        return "正常。"
    text, _missing, _absent = _issue_conclusion(day)
    return text


def _next_step_for(day: dict) -> str:
    if clerk_correction(day):
        return CLERK_NEXT
    if not _is_workday(day):
        return NORMAL_NEXT
    if label("settlement_mode", day.get("settlementMode")) == "全勤推定":
        return NORMAL_NEXT
    if not day.get("calculated"):
        return _pending_next(day.get("calculatedReason"))
    if day.get("correctionId") or clerk_correction(day):
        return CORRECTED_NEXT
    if not flags(day.get("issueFlags")) and not (day.get("absentMinutes") or 0):
        return NORMAL_NEXT
    _, missing, absent = _issue_conclusion(day)
    # 旷工比缺卡更要紧：两个标志都在时，先按旷工给动作
    if missing and not absent:
        next_step = MISSING_PUNCH_NEXT
    else:
        next_step = FOLDED_ABSENT_NEXT if _fold_bits(day.get("segments") or []) else ABSENT_NEXT
    return next_step if review_state(day) else next_step + " " + CONFIRM_HINT


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    query = str(arguments.get("employee", "")).strip()
    date_str = str(arguments.get("date", "")).strip()
    try:
        date_cls.fromisoformat(date_str)
    except ValueError:
        return ToolOutcome(f"日期格式不对：{date_str}，要 YYYY-MM-DD。", {"outcome": "bad_input"}, is_error=True)

    try:
        emp = await resolve_employee(api, token, query)
    except ResolveError as err:
        return ToolOutcome(str(err), {"outcome": "unresolved"}, is_error=True)

    try:
        period = (await api.period_for_date(token, date_str) or {}).get("code")
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}", {"outcome": "error"}, is_error=True)
    if not period:
        return ToolOutcome(f"{date_str} 还没有周期：这一天不在任何已登记的结算周期里。", {"outcome": "not_found"}, is_error=True)
    try:
        view = await api.get_employee_period(token, period, emp["id"])
    except BackendError as err:
        if err.status == 404:
            return ToolOutcome(f"{period} 里没有这个人的排班或周期不存在", {"outcome": "not_found"}, is_error=True)
        return ToolOutcome(f"查询没有完成：{err.message}", {"outcome": "error"}, is_error=True)

    days = view.get("days") or []
    day = next((d for d in days if d.get("date") == date_str), None)
    if day is None:
        return ToolOutcome(
            f"{date_str} 不在 {period} 的排班里（这天可能在入职前 / 离职后，或本月还没排班）",
            {"outcome": "not_in_view"}, is_error=True,
        )

    account = _account(emp)
    summary = view.get("summary") or {}
    department = summary.get("departmentName") or "无部门"
    group_name = summary.get("attendanceGroupName") or "无考勤组"
    day_weekday = weekday(date_str)
    echo = f"{emp.get('name')} / {account or '无企微账号'} / {department} / {group_name} / {date_str}（{day_weekday}）"

    conclusion = conclusion_for(day)
    confirmation_note = _confirmation_note(day) if _is_workday(day) else None
    if confirmation_note:
        conclusion += " " + confirmation_note
    overtime_minutes = day.get("overtimeMinutes") or 0
    clerk = clerk_correction(day)
    if overtime_minutes > 0 and not clerk:
        conclusion += f" 加班 {round(overtime_minutes / 60, 2):g} 小时。"
    confirmed = _is_workday(day) and active_confirmation(day) is not None
    next_step = _next_step_for(day) + (" " + CONFIRMED_NEXT if confirmed else "")

    presumed_present = label("settlement_mode", day.get("settlementMode")) == "全勤推定"

    basis_lines: list[str] = []
    if not presumed_present:
        basis_lines.extend(segment_lines(day))
    punches = day.get("punches") or []
    basis_lines.append("、".join(_punch_line(p) for p in punches) if punches else "当天没有打卡")
    request_details = day.get("requestDetails") or []
    basis_lines.extend(_request_line(d) for d in request_details)
    applied = applied_requests(day.get("requests") or [])
    if applied:
        basis_lines.append("核算采用：" + "、".join(applied))
    adjusted = [(a, describe_adjustment(a, kind_text(a))) for a in day.get("appliedRequests") or []]
    adjusted = [(a, reason) for a, reason in adjusted if reason]
    basis_lines.extend(annotation(a.get("effectiveMinutes") or 0, a.get("rawMinutes") or 0, reason, only_fragmented=fragmented_only(a.get("adjustment")))
                       for a, reason in adjusted)
    if adjusted:
        next_step += " " + ADJUSTED_NEXT
    warning_texts = [label("calc_warning", w) for w in day.get("warnings") or []]
    # 全勤推定天后端本就不产打卡类警告，剩下的（未指定班次 / 假勤晚于截止 / 申请时段与班次无交集）
    # 仍解释了这天的假勤为什么没算数，不能一并隐藏
    basis_lines.extend(warning_texts)

    group, shift, unavailable = await _config_section(api, token, emp["id"], date_str)
    source = (await schedule_sources(api, token, emp["id"], date_str, date_str) or {}).get(date_str)
    if source and clerk and await clerk_scheduled(api, token, emp["id"], date_str, clerk.get("id")):
        source = CLERK_SCHEDULE
        basis_lines.append(f"排班来源：{source}（系统原来这天没排班，选以文员为准时一并排上；解除时一并撤掉）")
    elif source:
        basis_lines.append(f"排班来源：{source}" + (f"（{OVERRIDE_NOTE}）" if source in OVERRIDES else ""))
    day_group_name = group.get("name") if group else None
    if presumed_present:
        # 全勤推定不判罚，段级迟到早退分析和考勤组折算阶梯文案在这天不适用
        basis_lines.append(f"考勤组「{day_group_name or group_name}」全勤推定：不看打卡，不判迟到、早退、缺卡、旷工。")
    elif unavailable:
        basis_lines.append(unavailable)
    else:
        basis_lines.append(_group_text(group))
        if shift:
            basis_lines.append(_shift_text(shift))
    basis = "\n".join(basis_lines)

    segs_sorted = sorted(day.get("segments") or [], key=lambda s: s.get("index", 0))
    seg_lines = segment_lines(day)
    folded_late = [s.get("arrivalDelayMinutes") or 0 for s in segs_sorted if s.get("lateFoldedIntoAbsence")]
    folded_early = [s.get("departureAdvanceMinutes") or 0 for s in segs_sorted if s.get("earlyLeaveFoldedIntoAbsence")]

    note = await stale_note(api, token, period)
    if note:
        conclusion += "\n" + note

    structured = {
        "outcome": "ok",
        "scheduleSource": source,
        "staleNote": note,
        "employee": {"employeeId": emp.get("id"), "name": emp.get("name"), "account": account, "department": department, "attendanceGroup": group_name},
        "date": date_str,
        "weekday": day_weekday,
        "state": day_state(day),
        "shift": day.get("shiftName"),
        "verdict": {
            "flags": flags(day.get("issueFlags")),
            "lateMinutes": day.get("lateMinutes") or 0,
            "earlyLeaveMinutes": day.get("earlyLeaveMinutes") or 0,
            "absentMinutes": day.get("absentMinutes") or 0,
            "overtimeHours": round(overtime_minutes / 60, 2),
            "foldedLateMinutes": sum(folded_late) if folded_late else None,
            "foldedEarlyLeaveMinutes": sum(folded_early) if folded_early else None,
            "corrected": is_corrected(day),
            "clerkSheet": clerk is not None,
            "confirmed": confirmed,
        },
        "segments": [{**s, "text": t} for s, t in zip(segs_sorted, seg_lines)],
        "punches": punches,
        "requests": request_details,
        "applied": applied,
        "adjustments": [{"kind": kind_text(a), "rawMinutes": a.get("rawMinutes") or 0, "effectiveMinutes": a.get("effectiveMinutes") or 0, "reason": reason}
                        for a, reason in adjusted],
        "warnings": warning_texts,
        "config": {"group": group, "shift": shift, "unavailable": unavailable},
    }
    return ToolOutcome(four_parts(echo, conclusion, basis, next_step), structured)


SPEC = ToolSpec(
    name="hrc_explain_day",
    description=DESCRIPTION,
    input_schema=INPUT_SCHEMA,
    output_schema=OUTPUT_SCHEMA,
    permission="Attendance.Periods",
    handler=run,
)
