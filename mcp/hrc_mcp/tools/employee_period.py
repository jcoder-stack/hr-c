from .. import calendar_view
from ..apps import CALENDAR_URI
from ..backend import BackendError, HrcApi
from ..changes.resolve import ResolveError
from ..changes.resolve import employee as resolve_employee
from ..days import (corrected_from, day_state, flags, has, is_active_correction, is_confirm_correction, is_confirmed, is_corrected, minutes,
                    weekday)
from ..labels import label
from ..text import four_parts
from ..periods import stale_note
from . import ToolOutcome, ToolSpec
from .find_employee import _account

DESCRIPTION = (
    "某人某个月的考勤：月度指标、需要处理的日子（异常 / 告警 / 纠正 / 未核算）、请假分类、配置问题，以及周期内每一天的月历。"
    "支持界面的客户端显示交互月历卡片；不显示卡片时默认只给指标与需要处理的日子，HR 明确说「用表格显示」或看不到月历时，"
    "带 table=true 拿整张月历表，表请原样贴给 HR，不要重排，也不要改日期和数字。"
    "不要用它回答「为什么」——它给的是结果数字：问「为什么判旷工」用 hrc_explain_day；"
    "问「为什么和外部数字不一样」用 hrc_reconcile_metrics 的单个数字写法；问全公司谁有异常用 hrc_list_period_issues。"
)

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "employee": {"type": "string", "description": "姓名或企微账号"},
        "period": {"type": "string", "description": "周期编码，如 2026-08"},
        "table": {"type": "boolean", "description": "默认不带；只有 HR 明确说要表格、或明确说看不到月历时才设为 true，答复里一定带整张月历表。HR 再问一次同一个月不等于没看到月历，照常不带"},
    },
    "required": ["employee", "period"],
}

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "outcome": {"type": "string"},
        "employee": {"type": "object"},
        "period": {"type": "string"},
        "isSnapshot": {"type": "boolean"},
        "summary": {"type": "object"},
        "uncalculatedWorkdays": {"type": "object"},
        "notableDays": {"type": "array", "items": {"type": "object"}},
        "setupIssues": {"type": "array", "items": {"type": "object"}},
        "headline": {"type": "string", "description": "月度结论一句话，卡片顶部显示"},
        "firstWeekday": {"type": "integer", "description": "周期第一天是星期几，1=周一 … 7=周日"},
        "legend": {"type": "object", "description": "status → 中文含义；none 表示这天没有排班数据"},
        "counts": {"type": "object"},
        "days": {
            "type": "array",
            "items": {"type": "object", "description": "周期内每一天一条（含正常日与休息日）。weekendWorkday=true 表示这天是周六或周日但排了班，且有旷工、异常或请假，别当成休息日；"
                                                       "scheduleSource 为这天的排班来源（员工 / 考勤组排班覆盖即例外排班、节假日日历、考勤组排班规律），没取到为 null"},
        },
    },
}

NEXT_STEP = (
    "某天为什么这么判 → hrc_explain_day（带日期）；这个月的异常归类与还能不能补卡 → hrc_classify_employee_issues；"
    "数字是不是过时 → hrc_get_period_status。"
    "有异常时可以问 HR 要不要分析可能的原因（推测），要的话用 hrc_get_employee_evidence。"
)


def _is_workday(day: dict) -> bool:
    return day.get("kind") in (0, "ScheduledWorkday")


def _missing_segment_text(name: str, segs: list[dict], field: str) -> str:
    idx = next((i for i, s in enumerate(segs, start=1) if s.get(field) is None), None)
    return f"{name}（第 {idx} 段）" if idx and len(segs) > 1 else name


def _issue_description(day: dict) -> str:
    issue_flags = day.get("issueFlags")
    fl = flags(issue_flags)
    if not fl:
        return ""
    segs = sorted(day.get("segments") or [], key=lambda s: s.get("index", 0))
    bits = []
    if has(issue_flags, "ShiftMismatch"):
        raw = corrected_from(day)
        bits.append(f"班次与打卡不符，待处理：这一天整天不计出勤、工时、请假、外出、出差，判罚也挂起{f'（按排班原算 {raw}）' if raw else ''}，改排班或确认无误后计入")
    if has(issue_flags, "Absent"):
        fold_bits = []
        for s in segs:
            delay = s.get("arrivalDelayMinutes") or 0
            if s.get("lateFoldedIntoAbsence") and delay:
                fold_bits.append(f"迟到 {delay} 分已整段折算")
            advance = s.get("departureAdvanceMinutes") or 0
            if s.get("earlyLeaveFoldedIntoAbsence") and advance:
                fold_bits.append(f"早退 {advance} 分已整段折算")
        suffix = f"（{'；'.join(fold_bits)}）" if fold_bits else ""
        bits.append(f"旷工 {minutes(day.get('absentMinutes'))}{suffix}")
    if has(issue_flags, "MissingCheckIn"):
        bits.append(_missing_segment_text("缺上班卡", segs, "checkInLocal"))
    if has(issue_flags, "MissingCheckOut"):
        bits.append(_missing_segment_text("缺下班卡", segs, "checkOutLocal"))
    if has(issue_flags, "Late") and not has(issue_flags, "Absent"):
        bits.append(f"迟到 {minutes(day.get('lateMinutes'))}")
    if has(issue_flags, "EarlyLeave") and not has(issue_flags, "Absent"):
        bits.append(f"早退 {minutes(day.get('earlyLeaveMinutes'))}")
    return "；".join(bits)


def _is_notable(day: dict) -> bool:
    if day.get("warnings"):
        return True
    if is_corrected(day):
        return True
    if _is_workday(day) and not day.get("calculated"):
        return True
    return bool(flags(day.get("issueFlags")))


def _notable_line(day: dict) -> str:
    header = f"{day['date'][5:]} {weekday(day['date'])} {day.get('shiftName') or '无班次'}"
    parts = []
    if is_corrected(day):
        corrections = day.get("corrections") or []
        active = next((c for c in corrections if is_active_correction(c) and not is_confirm_correction(c)), corrections[0] if corrections else None)
        detail = (active or {}).get("detail") or "已纠正"
        raw = day.get("rawFigures") or {}
        raw_flags = flags(raw.get("issueFlags"))
        raw_suffix = f"（原算 {'、'.join(raw_flags)} {minutes(raw.get('absentMinutes'))}）" if raw_flags else ""
        parts.append(f"已纠正：{detail}{raw_suffix}")
    elif _is_workday(day) and not day.get("calculated"):
        parts.append(day_state(day))
    else:
        parts.append(_issue_description(day))
    if is_confirmed(day):
        parts.append("确认无误")
    if day.get("warnings"):
        parts.append("；".join(label("calc_warning", w) for w in day["warnings"]))
    return header + "｜" + "｜".join(p for p in parts if p)


def _notable_day_entry(day: dict) -> dict:
    return {
        "date": day["date"],
        "weekday": weekday(day["date"]),
        "shift": day.get("shiftName"),
        "state": day_state(day),
        "flags": flags(day.get("issueFlags")),
        "lateMinutes": day.get("lateMinutes") or 0,
        "earlyLeaveMinutes": day.get("earlyLeaveMinutes") or 0,
        "absentMinutes": day.get("absentMinutes") or 0,
        "overtimeMinutes": day.get("overtimeMinutes") or 0,
        "foldedLate": any(s.get("lateFoldedIntoAbsence") for s in day.get("segments") or []),
        "warnings": [label("calc_warning", w) for w in day.get("warnings") or []],
        "corrected": is_corrected(day),
        "confirmed": is_confirmed(day),
    }


def _uncalculated_breakdown(days: list[dict]) -> dict[str, int]:
    counts: dict[str, int] = {}
    for d in days:
        if _is_workday(d) and not d.get("calculated"):
            key = label("calculated_reason", d.get("calculatedReason"))
            counts[key] = counts.get(key, 0) + 1
    return counts


def _no_punch_paragraph(days: list[dict], employment: dict) -> str | None:
    workdays = [d for d in days if _is_workday(d)]
    if not workdays or not all(not d.get("punches") for d in workdays):
        return None
    all_requests = [rd for d in days for rd in (d.get("requestDetails") or [])]
    if not all_requests:
        text = "整月没有任何打卡，也没有假勤申请。"
    else:
        not_approved = len([r for r in all_requests if r.get("status") not in (0, "Approved")])
        text = f"整月没有任何打卡；覆盖本月的 {len(all_requests)} 张申请里 {not_approved} 张没通过。"
    hire = employment.get("hireDate") or "未登记"
    leave = employment.get("leaveDate") or "未登记"
    return text + f"按旷工处理之前先确认入职（{hire}）与离职（{leave}）日期。"


def _hours(m: int) -> str:
    return f"{m / 60:.2f}".rstrip("0").rstrip(".")


def _summary_line(summary: dict) -> str:
    pending = summary.get("shiftMismatchPendingDays") or 0
    pending_text = f"、班次不符待处理 {pending} 天" if pending > 0 else ""
    overtime = summary.get("overtimeMinutes") or 0
    overtime_text = f"加班 {_hours(overtime)} 小时；" if overtime > 0 else ""
    holidays = summary.get("publicHolidayDays") or 0
    total = summary.get("totalAttendanceDays")
    holiday_text = f"、总出勤 {total} 天（应出勤与总出勤含法定假 {holidays} 天）" if holidays > 0 or (total is not None and total != summary.get("actualWorkDays")) else ""
    not_employed = summary.get("notEmployedDays") or 0
    if not_employed > 0:
        holiday_text += f"、应出勤按整月给，其中不在职 {not_employed} 天计入缺勤"
    paid_rest = summary.get("paidRestDays") or 0
    if paid_rest > 0:
        holiday_text += f"、调休（算出勤）{paid_rest} 天计入应出勤与总出勤"
    adjustment = summary.get("scheduleAdjustmentDays") or 0
    if adjustment:
        holiday_text += f"、应出勤按考勤组标准规律给，个人调班的差异 {adjustment} 天已加回"
    return (
        f"应出勤 {summary.get('scheduledDays')} 天、已核算 {summary.get('calculatedDays')} 天、实际出勤 {summary.get('actualWorkDays')} 天{holiday_text}{pending_text}；"
        f"旷工 {summary.get('absentDays')} 天（{minutes(summary.get('absentMinutes'))}）、请假 {summary.get('leaveDays')} 天、"
        f"外出 {summary.get('outingDays', 0)} 天、出差 {summary.get('businessTripDays', 0)} 天；"
        f"迟到 {summary.get('lateCount')} 次、早退 {summary.get('earlyLeaveCount', 0)} 次、"
        f"缺上班卡 {summary.get('missingCheckInCount')} 次、缺下班卡 {summary.get('missingCheckOutCount')} 次；"
        f"{overtime_text}异常 {summary.get('issueDays')} 天。"
    ) + _report_line(summary.get("reportFigures"))


def _report_line(report: dict | None) -> str:
    """个人页数字卡与月报里这个人那张表的出勤列同一算法；HR 拿月报对数时以这一句为准。"""
    if not report:
        return ""
    sheet = label("pay_type", report.get("sheet"))
    penalty = report.get("penaltyDays") or 0
    penalty_text = f"（含迟到早退折事假 {penalty:g} 天）" if penalty > 0 else ""
    if report.get("weekdayScheduledDays") is None:
        return (f"月报{sheet}表：应出勤 {report.get('scheduledDays')} 天、实际出勤 {report.get('actualDays')} 天、"
                f"总出勤 {report.get('totalDays')} 天、月缺勤 {report.get('absenceDays')} 天{penalty_text}。")
    return (f"月报{sheet}表：周一至周五应出勤 {report.get('weekdayScheduledDays')} 天、实际出勤 {report.get('weekdayActualDays')} 天、"
            f"月缺勤 {report.get('weekdayAbsenceDays')} 天；周一至周六应出勤 {report.get('scheduledDays')} 天、"
            f"实际出勤 {report.get('actualDays')} 天、月缺勤 {report.get('absenceDays')} 天{penalty_text}。")


def _leave_by_type_text(leave_by_type: list[dict]) -> str:
    return "、".join(f"{label('leave_type', it.get('leaveType'))} {it.get('days')} 天（{minutes(it.get('minutes'))}）" for it in leave_by_type)


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    query = str(arguments.get("employee", "")).strip()
    period = str(arguments.get("period", "")).strip()
    try:
        emp = await resolve_employee(api, token, query)
    except ResolveError as err:
        return ToolOutcome(str(err), {"outcome": "unresolved"}, is_error=True)

    try:
        view = await api.get_employee_period(token, period, emp["id"])
        setup_issues = (await api.list_setup_issues(token, period, employee_id=emp["id"])).get("items") or []
    except BackendError as err:
        if err.status == 404:
            return ToolOutcome(f"{period} 里没有这个人的排班或周期不存在", {"outcome": "not_found"}, is_error=True)
        return ToolOutcome(f"查询没有完成：{err.message}", {"outcome": "error"}, is_error=True)

    summary = view.get("summary") or {}
    days = view.get("days") or []
    employment = view.get("employment") or {}
    is_snapshot = bool(view.get("isSnapshot"))
    account = _account(emp)
    department = summary.get("departmentName") or "无部门"
    group = summary.get("attendanceGroupName") or "无考勤组"

    echo = f"{emp.get('name')} / {account or '无企微账号'} / {department} / {group} / {period}（{'封账快照' if is_snapshot else '现算'}）"

    settlement_label = label("settlement_mode", summary.get("settlementMode"))
    if settlement_label == "人工核算":
        conclusion = "这个人这个月是人工核算，系统不出数字；排班、打卡与申请都在，但不核算。"
    else:
        conclusion = _summary_line(summary)
        uncalculated = _uncalculated_breakdown(days)
        if uncalculated:
            total = sum(uncalculated.values())
            detail = "、".join(f"{k} {v} 天" for k, v in uncalculated.items())
            conclusion += f" 还有 {total} 个工作日没有核算结果（{detail}），月报不含它们。"
        if label("employee_status", employment.get("status")) == "离职":
            conclusion += f" 已于 {employment.get('leaveDate')} 离职。"
        no_punch = _no_punch_paragraph(days, employment)
        if no_punch:
            conclusion += " " + no_punch

    notable = [d for d in days if _is_notable(d)]
    notable_dates = {d["date"] for d in notable}
    # 用 Markdown 列表项：有的客户端（实测 WorkBuddy）会把没有列表符号的几行并成一句话，要留意的日子就容易被看漏
    lines = (["需要处理的日子："] + [f"- {_notable_line(d)}" for d in notable]) if notable else ["这个月没有需要处理的日子。"]
    normal_workdays = len([d for d in days if _is_workday(d) and d["date"] not in notable_dates])
    rest_days = len([d for d in days if not _is_workday(d)])
    lines.append(f"其余 {normal_workdays} 个工作日正常，{rest_days} 天休息 / 节假日。")
    leave_by_type = summary.get("leaveByType") or []
    if leave_by_type:
        lines.append(f"请假分类：{_leave_by_type_text(leave_by_type)}")
    if setup_issues:
        lines.append("配置问题：" + "、".join(label("setup_issue", si.get("type")) for si in setup_issues))
    basis = "\n".join(lines)

    headline = conclusion
    note = await stale_note(api, token, period)
    if note:
        conclusion += "\n" + note
    cells, sources_unavailable = await calendar_view.build(api, token, emp["id"], view)

    structured = {
        "outcome": "ok",
        "staleNote": note,
        "employee": {"employeeId": emp.get("id"), "name": emp.get("name"), "account": account, "department": department, "attendanceGroup": group},
        "period": period,
        "isSnapshot": is_snapshot,
        "summary": {
            **summary,
            "overtimeHours": round((summary.get("overtimeMinutes") or 0) / 60, 2),
            "settlementMode": settlement_label,
            "leaveByType": [{"leaveType": label("leave_type", it.get("leaveType")), "minutes": it.get("minutes"), "days": it.get("days")} for it in leave_by_type],
        },
        "uncalculatedWorkdays": _uncalculated_breakdown(days),
        "notableDays": [_notable_day_entry(d) for d in notable],
        "setupIssues": setup_issues,
        "headline": headline,
        **(calendar_view.calendar_structured(cells) if cells else {}),
    }
    if arguments.get("table") and cells:
        extra = [ln for ln in lines if ln.startswith(("请假分类：", "配置问题："))]
        table_basis = calendar_view.count_line(cells) + calendar_view.table(cells) + calendar_view.override_line(cells, sources_unavailable) + ("\n" + "\n".join(extra) if extra else "")
        return ToolOutcome(four_parts(echo, conclusion, table_basis, NEXT_STEP), structured)
    # 卡片画出了整月；没有卡片时默认不贴表，免得回复太长
    app_text = four_parts(echo, "支持界面的客户端会显示交互月历；没看到月历时，说“用表格显示”即可拿到整张表。" + conclusion, basis, NEXT_STEP) if cells else None
    return ToolOutcome(four_parts(echo, conclusion, basis, NEXT_STEP), structured, app_text=app_text)


SPEC = ToolSpec(
    name="hrc_get_employee_period",
    description=DESCRIPTION,
    input_schema=INPUT_SCHEMA,
    output_schema=OUTPUT_SCHEMA,
    permission="Attendance.Periods",
    handler=run,
    ui_uri=CALENDAR_URI,
)
