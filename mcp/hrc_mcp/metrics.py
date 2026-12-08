"""13 个受控考勤指标的注册表：每个指标知道怎么从周期视图里读出「我们的值」与人话分解。

「我们的值」一律取自后端 `summary.*`（或按后端已给的定义做单位换算），不在这里重新计算业务口径；
分解句复用 `classify_employee_issues` / `employee_period` 里已经写好的归类与措辞，避免同一句话有第二份实现。
"""

from dataclasses import dataclass, field
from typing import Callable

from .days import flags, has, hours, is_confirmed, is_shift_mismatch_pending, minutes, segment_lines
from .labels import label
from .tools.classify_employee_issues import _ABSENCE_LABELS, _analyze_absence
from .tools.employee_period import _missing_segment_text


@dataclass
class Metric:
    key: str
    name: str
    unit: str  # "分钟" | "小时" | "天" | "次" | "文字"
    value: Callable[[dict, str | None], float | str | None]
    breakdown: Callable[[dict, str | None], list[str]]
    extra_units: tuple[str, ...] = field(default_factory=tuple)
    # 数字是否由打卡算出：全勤推定的工作日不看打卡，这类数字与企微没有可比性；请假等单据与排班类照常
    punch_based: bool = field(kw_only=True)


def _mmdd(iso_date: str) -> str:
    return iso_date[5:]


def _confirmed_tag(day: dict) -> str:
    """分解里列出的日子若 HR 已确认无误，就在这天后面标出来，别让人以为这天没人看过。"""
    return "（确认无误）" if is_confirmed(day) else ""


def _is_workday(day: dict) -> bool:
    return day.get("kind") in (0, "ScheduledWorkday")


def _find_day(view: dict, date: str | None) -> dict | None:
    if date is None:
        return None
    return next((d for d in (view.get("days") or []) if d.get("date") == date), None)


def _trim(value) -> str:
    # 业务方看的是「20」不是「20.0」；只有小数部分非零才保留，且最多两位（后端合计与分项相减都只需要两位）
    if isinstance(value, int):
        return str(value)
    if float(value).is_integer():
        return str(int(value))
    return f"{value:.2f}".rstrip("0").rstrip(".")


# ---- WorkMinutes ----

def _work_minutes_value(view: dict, _date: str | None = None):
    return (view.get("summary") or {}).get("totalWorkMinutes")


def _pending_note(summary: dict) -> list[str]:
    pending = summary.get("shiftMismatchPendingDays") or 0
    return [f"另有 {_trim(pending)} 天班次与打卡不符待处理，未计入"] if pending > 0 else []


def _pending_tag(day: dict) -> str:
    """逐日列出的分钟若落在待处理的天，汇总里并没有算它，要标出来，否则逐日加总对不上汇总。"""
    return "（待处理，未计入）" if is_shift_mismatch_pending(day) else ""


def _work_minutes_breakdown(view: dict, _date: str | None = None) -> list[str]:
    summary = view.get("summary") or {}
    days = view.get("days") or []
    calculated, pending = summary.get("calculatedDays") or 0, summary.get("shiftMismatchPendingDays") or 0
    counted = f"已核算 {_trim(calculated)} 天中 {_trim(calculated - pending)} 天" if pending > 0 else f"已核算 {_trim(calculated)} 个工作日"
    lines = [f"{counted}的班内净工时之和"]
    by_date = {d["date"]: d for d in days}
    zero_dates = [d["date"] for d in days if _is_workday(d) and d.get("calculated") and not is_shift_mismatch_pending(d)
                  and not (d.get("totalWorkMinutes") or 0)]
    if zero_dates:
        lines.append("工时为 0 的已核算工作日：" + "、".join(_mmdd(d) + _confirmed_tag(by_date[d]) for d in sorted(zero_dates)))
    return lines + _pending_note(summary)


# ---- ScheduledDays ----

_DAY_KIND_ORDER = ["工作日", "休息日", "法定节假日", "公司假日", "调休（算出勤）"]


def _scheduled_days_value(view: dict, _date: str | None = None):
    # 与企微比的值：企微的应出勤不含法定假，也只算在职的日子；系统计入的这两部分先去掉
    summary = view.get("summary") or {}
    scheduled = summary.get("scheduledDays")
    if scheduled is None:
        return None
    return (scheduled - (summary.get("publicHolidayDays") or 0) - (summary.get("notEmployedDays") or 0)
            - (summary.get("scheduleAdjustmentDays") or 0) - (summary.get("paidRestDays") or 0))


def _scheduled_days_breakdown(view: dict, _date: str | None = None) -> list[str]:
    counts = {name: 0 for name in _DAY_KIND_ORDER}
    for d in view.get("days") or []:
        zh = label("day_kind", d.get("kind"))
        if zh in counts:
            counts[zh] += 1
    lines = ["、".join(f"{name} {n}" for name, n in counts.items())]
    holidays = (view.get("summary") or {}).get("publicHolidayDays") or 0
    if holidays > 0:
        lines.append(f"系统月报的应出勤另含法定假 {holidays} 天，企微不含，这里比的是去掉法定假的数")
    paid_rest = (view.get("summary") or {}).get("paidRestDays") or 0
    if paid_rest > 0:
        lines.append(f"系统月报的应出勤另含调休（算出勤）{paid_rest} 天，企微当作休息日，这里比的是去掉之后的数")
    adjustment = (view.get("summary") or {}).get("scheduleAdjustmentDays") or 0
    if adjustment:
        lines.append(f"系统月报的应出勤按考勤组标准规律给，个人调班的差异 {adjustment} 天已加回，企微按实际排班，这里比的是去掉之后的数")
    not_employed = (view.get("summary") or {}).get("notEmployedDays") or 0
    if not_employed > 0:
        lines.append(f"系统月报的应出勤按整月给，另含不在职的 {not_employed} 天（计入缺勤），企微不含，这里比的是去掉之后的数")
    employment = view.get("employment") or {}
    hire, leave = employment.get("hireDate"), employment.get("leaveDate")
    if hire or leave:
        bits = [f"入职 {hire}"] if hire else []
        if leave:
            bits.append(f"离职 {leave}")
        lines.append("；".join(bits))
    return lines


# ---- ActualAttendanceDays ----

def _actual_attendance_value(view: dict, _date: str | None = None):
    return (view.get("summary") or {}).get("actualWorkDays")


def _actual_attendance_breakdown(view: dict, _date: str | None = None) -> list[str]:
    summary = view.get("summary") or {}
    scheduled, calculated = summary.get("scheduledDays") or 0, summary.get("calculatedDays") or 0
    absent, leave, actual = summary.get("absentDays") or 0, summary.get("leaveDays") or 0, summary.get("actualWorkDays") or 0
    pending = summary.get("shiftMismatchPendingDays") or 0
    pending_term = f" − 班次不符待处理 {_trim(pending)} 天" if pending > 0 else ""
    # 应出勤、已核算里计入的法定假、调休等不是上班日，不进实际出勤
    holidays = ((summary.get("publicHolidayDays") or 0) + (summary.get("notEmployedDays") or 0)
                + (summary.get("scheduleAdjustmentDays") or 0) + (summary.get("paidRestDays") or 0))
    calculated = calculated - holidays
    lines = [f"已核算 {_trim(calculated)} 天 − 旷工 {_trim(absent)} 天 − 请假 {_trim(leave)} 天{pending_term} = {_trim(actual)} 天"]
    total = summary.get("totalAttendanceDays")
    if total is not None and total != actual:
        lines.append(f"总出勤 {_trim(total)} 天 = 实际出勤 + 法定假 {_trim(holidays)} 天 + 算出勤的请假 {_trim(summary.get('creditedLeaveDays') or 0)} 天；企微没有这一项")
    subtracted = round(calculated - absent - leave - pending, 2)
    if subtracted != actual:
        lines.append(f"（后端合计 {_trim(actual)}，分项相减 {_trim(subtracted)}，差在四舍五入）")
    if scheduled - holidays > calculated:
        lines.append(f"还有 {scheduled - holidays - calculated} 个工作日未核算，不计入实际出勤")
    return lines


# ---- LateMinutes / EarlyLeaveMinutes（结构对称，折算入旷工的单独列出） ----

def _late_minutes_value(view: dict, _date: str | None = None):
    return (view.get("summary") or {}).get("lateMinutes")


def _late_minutes_breakdown(view: dict, _date: str | None = None) -> list[str]:
    lines = []
    for d in view.get("days") or []:
        late = d.get("lateMinutes") or 0
        if late > 0:
            lines.append(f"{_mmdd(d['date'])} 迟到 {late} 分{_confirmed_tag(d)}")
    for d in view.get("days") or []:
        folded = sum(s.get("arrivalDelayMinutes") or 0 for s in d.get("segments") or []
                     if s.get("lateFoldedIntoAbsence") and (s.get("arrivalDelayMinutes") or 0) > 0)
        if folded:
            lines.append(f"{_mmdd(d['date'])} 到岗晚 {folded} 分，已整段折算为旷工，不计入迟到{_confirmed_tag(d)}")
    return lines or ["没有分项"]


def _early_leave_minutes_value(view: dict, _date: str | None = None):
    return (view.get("summary") or {}).get("earlyLeaveMinutes")


def _early_leave_minutes_breakdown(view: dict, _date: str | None = None) -> list[str]:
    lines = []
    for d in view.get("days") or []:
        early = d.get("earlyLeaveMinutes") or 0
        if early > 0:
            lines.append(f"{_mmdd(d['date'])} 早退 {early} 分{_confirmed_tag(d)}")
    for d in view.get("days") or []:
        folded = sum(s.get("departureAdvanceMinutes") or 0 for s in d.get("segments") or []
                     if s.get("earlyLeaveFoldedIntoAbsence") and (s.get("departureAdvanceMinutes") or 0) > 0)
        if folded:
            lines.append(f"{_mmdd(d['date'])} 离岗早 {folded} 分，已整段折算为旷工，不计入早退{_confirmed_tag(d)}")
    return lines or ["没有分项"]


# ---- LateCount / EarlyLeaveCount（按班段数，与后端 summary 同一口径；折算入旷工的段后端不计，这里也不列） ----

def _segments_with(view: dict, field: str):
    """逐日逐段取 `field`（lateMinutes / earlyLeaveMinutes）大于 0 的班段，给出这天、段序（从 1 起）与分钟数。"""
    for d in view.get("days") or []:
        segs = sorted(d.get("segments") or [], key=lambda s: s.get("index", 0))
        for pos, s in enumerate(segs, start=1):
            if (s.get(field) or 0) > 0:
                yield d, pos, s[field]


def _count_breakdown(view: dict, field: str, word: str, summary_key: str) -> list[str]:
    lines = [f"{_mmdd(d['date'])} 第 {pos} 段 {word} {mins} 分{_confirmed_tag(d)}" for d, pos, mins in _segments_with(view, field)]
    listed = len(lines)
    total = (view.get("summary") or {}).get(summary_key)
    if total is None:
        total = listed
    if not lines and not total:
        return ["没有分项"]
    note = f"（逐日列出 {listed} 次）" if listed != total else ""
    return [*lines, f"合计 {total} 次{note}"]


def _late_count_value(view: dict, _date: str | None = None):
    return (view.get("summary") or {}).get("lateCount")


def _late_count_breakdown(view: dict, _date: str | None = None) -> list[str]:
    return _count_breakdown(view, "lateMinutes", "迟到", "lateCount")


def _early_leave_count_value(view: dict, _date: str | None = None):
    return (view.get("summary") or {}).get("earlyLeaveCount")


def _early_leave_count_breakdown(view: dict, _date: str | None = None) -> list[str]:
    return _count_breakdown(view, "earlyLeaveMinutes", "早退", "earlyLeaveCount")


# ---- AbsentMinutes（归类复用 hrc_classify_employee_issues 的判定，措辞不重写第二遍） ----

def _absent_minutes_value(view: dict, _date: str | None = None):
    return (view.get("summary") or {}).get("absentMinutes")


def _absent_minutes_breakdown(view: dict, _date: str | None = None) -> list[str]:
    days = view.get("days") or []
    absence = _analyze_absence(days)
    by_date = {d["date"]: d for d in days}
    lines = [
        f"{_mmdd(dt)} 旷工 {by_date[dt].get('absentMinutes') or 0} 分（{zh}）{_confirmed_tag(by_date[dt])}"
        for key, zh in _ABSENCE_LABELS for dt in sorted(absence[key])
    ]
    return lines or ["没有分项"]


# ---- MissingPunchCount ----

def _missing_punch_count_value(view: dict, _date: str | None = None):
    summary = view.get("summary") or {}
    return (summary.get("missingCheckInCount") or 0) + (summary.get("missingCheckOutCount") or 0)


def _missing_punch_count_breakdown(view: dict, _date: str | None = None) -> list[str]:
    lines = []
    for d in view.get("days") or []:
        issue_flags = d.get("issueFlags")
        segs = sorted(d.get("segments") or [], key=lambda s: s.get("index", 0))
        if has(issue_flags, "MissingCheckIn"):
            lines.append(f"{_mmdd(d['date'])} {_missing_segment_text('缺上班卡', segs, 'checkInLocal')}{_confirmed_tag(d)}")
        if has(issue_flags, "MissingCheckOut"):
            lines.append(f"{_mmdd(d['date'])} {_missing_segment_text('缺下班卡', segs, 'checkOutLocal')}{_confirmed_tag(d)}")
    return lines or ["没有分项"]


# ---- LeaveHours / OutingHours / BusinessTripDays ----

def _leave_hours_value(view: dict, _date: str | None = None):
    return round(((view.get("summary") or {}).get("leaveMinutes") or 0) / 60, 2)


def _leave_hours_breakdown(view: dict, _date: str | None = None) -> list[str]:
    summary = view.get("summary") or {}
    lines = [
        f"{label('leave_type', it.get('leaveType'))} {_trim(round((it.get('minutes') or 0) / 60, 2))} 小时（{_trim(it.get('days') or 0)} 天）"
        for it in summary.get("leaveByType") or []
    ]
    for d in view.get("days") or []:
        lm = d.get("leaveMinutes") or 0
        if lm > 0:
            lines.append(f"{_mmdd(d['date'])} 请假 {hours(lm)}{_confirmed_tag(d)}{_pending_tag(d)}")
    lines += _pending_note(summary)
    return lines or ["没有分项"]


def _outing_hours_value(view: dict, _date: str | None = None):
    return round(((view.get("summary") or {}).get("outingMinutes") or 0) / 60, 2)


def _outing_hours_breakdown(view: dict, _date: str | None = None) -> list[str]:
    lines = [f"{_mmdd(d['date'])} 外出 {hours(d['outingMinutes'])}{_confirmed_tag(d)}{_pending_tag(d)}" for d in view.get("days") or [] if (d.get("outingMinutes") or 0) > 0]
    lines += _pending_note(view.get("summary") or {})
    return lines or ["没有分项"]


def _business_trip_days_value(view: dict, _date: str | None = None):
    return (view.get("summary") or {}).get("businessTripDays")


def _business_trip_days_breakdown(view: dict, _date: str | None = None) -> list[str]:
    lines = [f"{_mmdd(d['date'])} 出差 {hours(d['businessTripMinutes'])}{_confirmed_tag(d)}{_pending_tag(d)}" for d in view.get("days") or [] if (d.get("businessTripMinutes") or 0) > 0]
    lines += _pending_note(view.get("summary") or {})
    return lines or ["没有分项"]


# ---- DayStatus（唯一需要 date 的指标；完整结论句由 hrc_explain_day 的内部函数拼，这里只给段级事实） ----

def _day_status_value(view: dict, date: str | None = None):
    day = _find_day(view, date)
    if day is None:
        return None
    return "、".join(flags(day.get("issueFlags"))) or "正常"


def _day_status_breakdown(view: dict, date: str | None = None) -> list[str]:
    day = _find_day(view, date)
    if day is None:
        return ["没有分项"]
    return segment_lines(day) or ["没有分项"]


METRICS: dict[str, Metric] = {
    "WorkMinutes": Metric("WorkMinutes", "实际工作时长", "分钟", _work_minutes_value, _work_minutes_breakdown, ("小时",), punch_based=True),
    "ScheduledDays": Metric("ScheduledDays", "应出勤", "天", _scheduled_days_value, _scheduled_days_breakdown, punch_based=False),
    "ActualAttendanceDays": Metric("ActualAttendanceDays", "实际出勤", "天", _actual_attendance_value, _actual_attendance_breakdown, punch_based=True),
    "LateMinutes": Metric("LateMinutes", "迟到", "分钟", _late_minutes_value, _late_minutes_breakdown, ("小时",), punch_based=True),
    "EarlyLeaveMinutes": Metric("EarlyLeaveMinutes", "早退", "分钟", _early_leave_minutes_value, _early_leave_minutes_breakdown, ("小时",), punch_based=True),
    "AbsentMinutes": Metric("AbsentMinutes", "旷工", "分钟", _absent_minutes_value, _absent_minutes_breakdown, ("小时",), punch_based=True),
    "MissingPunchCount": Metric("MissingPunchCount", "缺卡", "次", _missing_punch_count_value, _missing_punch_count_breakdown, punch_based=True),
    "LeaveHours": Metric("LeaveHours", "请假时长", "小时", _leave_hours_value, _leave_hours_breakdown, ("分钟",), punch_based=False),
    "OutingHours": Metric("OutingHours", "外出时长", "小时", _outing_hours_value, _outing_hours_breakdown, ("分钟",), punch_based=False),
    "BusinessTripDays": Metric("BusinessTripDays", "出差天数", "天", _business_trip_days_value, _business_trip_days_breakdown, punch_based=False),
    "LateCount": Metric("LateCount", "迟到次数", "次", _late_count_value, _late_count_breakdown, punch_based=True),
    "EarlyLeaveCount": Metric("EarlyLeaveCount", "早退次数", "次", _early_leave_count_value, _early_leave_count_breakdown, punch_based=True),
    "DayStatus": Metric("DayStatus", "当天结果", "文字", _day_status_value, _day_status_breakdown, punch_based=False),
}


# 企微月报的列名与知识库的指标中文名不一致时，HR 照抄月报列名也要认得
_ALIASES = {"缺卡次数": "MissingPunchCount"}


def parse_metric(text: str, names: dict[str, str]) -> str | None:
    query = text.strip()
    if query in _ALIASES:
        return _ALIASES[query]
    for key in METRICS:
        if key.lower() == query.lower():
            return key
    for key, zh in names.items():
        if zh == query and key in METRICS:
            return key
    return None


def convert(value: float, from_unit: str, to_unit: str) -> float:
    if from_unit == to_unit:
        return value
    if from_unit == "小时" and to_unit == "分钟":
        return value * 60
    if from_unit == "分钟" and to_unit == "小时":
        return value / 60
    raise ValueError(f"「{from_unit}」不能换算成「{to_unit}」：只支持分钟与小时互换，或相同单位")


def fmt(value, unit: str) -> str:
    if unit == "分钟":
        return minutes(int(value or 0))
    if unit == "小时":
        return f"{_trim(value)} 小时"
    if unit == "天":
        return f"{_trim(value)} 天"
    if unit == "次":
        return f"{int(value)} 次"
    return str(value)
