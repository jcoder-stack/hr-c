"""把周期视图里一天的原始字段翻成人话。纯函数，不打后端、不含业务参数。"""

from datetime import date, datetime, timezone
from zoneinfo import ZoneInfo

from .labels import label

TENANT_TZ = ZoneInfo("Asia/Shanghai")

# 位标志顺序即中文列表的输出顺序
FLAGS: list[tuple[int, str, str]] = [
    # 班次与打卡不符是整天的结论，其余判罚挂起，排最前
    (32, "ShiftMismatch", "班次与打卡不符"),
    (1, "Late", "迟到"),
    (2, "EarlyLeave", "早退"),
    (4, "MissingCheckIn", "缺上班卡"),
    (8, "MissingCheckOut", "缺下班卡"),
    (16, "Absent", "旷工"),
]

_WEEKDAY_ZH = ["一", "二", "三", "四", "五", "六", "日"]


def _flag_names(value) -> set[str]:
    if value is None:
        return set()
    if isinstance(value, int):
        return {name for bit, name, _ in FLAGS if value & bit}
    return {p.strip() for p in str(value).split(",") if p.strip() and p.strip() != "None"}


def flags(value) -> list[str]:
    names = _flag_names(value)
    return [zh for _, name, zh in FLAGS if name in names]


def has(value, name: str) -> bool:
    return name in _flag_names(value)


def is_shift_mismatch_pending(day: dict) -> bool:
    """与月报同一判定：已核算的工作日、生效值仍带班次与打卡不符。这样的天月报整天不计，改排班或确认无误后才计入。"""
    return day.get("kind") in (0, "ScheduledWorkday") and bool(day.get("calculated")) and has(day.get("issueFlags"), "ShiftMismatch")


def minutes(m: int | None) -> str:
    m = m or 0
    hours, rest = divmod(m, 60)
    if hours and rest:
        return f"{hours} 小时 {rest} 分"
    if hours:
        return f"{hours} 小时"
    return f"{rest} 分"


def hours(m: int | None) -> str:
    """请假、外出、出差的时长按小时带小数，与网页、导出和企微单据的「4.2 小时」同一写法；规则解释里的起步、零头仍用 minutes。"""
    value = round((m or 0) / 60, 2)
    return f"{value:g} 小时"


def clock(local_iso: str | None) -> str | None:
    # *Local 字段结尾常被后端多拼了个 "Z"，其实早已是上海挂钟时间；转时区反而会把时间错移 8 小时，这里只取子串
    if local_iso is None:
        return None
    return local_iso[11:16]


def weekday(iso_date: str) -> str:
    d = date.fromisoformat(iso_date)
    return "周" + _WEEKDAY_ZH[d.weekday()]


def day_state(day: dict) -> str:
    kind = day.get("kind")
    if kind not in (0, "ScheduledWorkday"):
        return label("day_kind", kind)
    if not day.get("calculated"):
        return label("calculated_reason", day.get("calculatedReason"))
    return "已核算"


def _segment_line(n: int, s: dict) -> str:
    if s.get("expectedStartLocal") == s.get("expectedEndLocal"):
        return f"第 {n} 段：无出勤要求（这一段被假勤盖满）"

    line = f"第 {n} 段 应到 {clock(s.get('expectedStartLocal'))}、应走 {clock(s.get('expectedEndLocal'))}"
    if s.get("expectedStartLocal") != s.get("plannedStartLocal") or s.get("expectedEndLocal") != s.get("plannedEndLocal"):
        line += f"（班次名义 {clock(s.get('plannedStartLocal'))}–{clock(s.get('plannedEndLocal'))}，按弹性到岗 / 当天申请收窄）"
    line += f"；实际 {clock(s.get('checkInLocal')) or '缺上班卡'} → {clock(s.get('checkOutLocal')) or '缺下班卡'}"

    arrival_delay = s.get("arrivalDelayMinutes") or 0
    if arrival_delay > 0:
        line += f"；到岗晚 {arrival_delay} 分"
        if s.get("lateFoldedIntoAbsence"):
            line += "，已整段折算为旷工"
        elif (s.get("lateMinutes") or 0) > 0:
            line += f"，记迟到 {s['lateMinutes']} 分"
        else:
            line += "，未记迟到"

    departure_advance = s.get("departureAdvanceMinutes") or 0
    if departure_advance > 0:
        line += f"；离岗早 {departure_advance} 分"
        if s.get("earlyLeaveFoldedIntoAbsence"):
            line += "，已整段折算为旷工"
        elif (s.get("earlyLeaveMinutes") or 0) > 0:
            line += f"，记早退 {s['earlyLeaveMinutes']} 分"
        else:
            line += "，未记早退"

    absent = s.get("absentMinutes") or 0
    if absent > 0:
        line += f"；旷工 {minutes(absent)}"

    return line


def segment_lines(day: dict) -> list[str]:
    segs = sorted(day.get("segments") or [], key=lambda s: s.get("index", 0))
    return [_segment_line(i, s) for i, s in enumerate(segs, start=1)]


def applied_requests(items: list[str]) -> list[str]:
    result = []
    for item in items:
        kind_part, _, rest = item.partition(" ")
        mins = int(rest.removesuffix("min"))
        if "/" in kind_part:
            kind, sub = kind_part.split("/", 1)
            result.append(f"{label('request_kind', kind)}（{label('leave_type', sub)}）{hours(mins)}")
        else:
            result.append(f"{label('request_kind', kind_part)} {hours(mins)}")
    return result


def _parse_utc(utc: str) -> datetime:
    dt = datetime.fromisoformat(utc)
    return dt if dt.tzinfo is not None else dt.replace(tzinfo=timezone.utc)


def makeup_deadline(utc: str | None, now: datetime) -> tuple[str, str]:
    # 9999 年是后端的"无限期"哨兵值；不解析它，直接当未设处理，绝不能让 9999 漏进文案
    if utc is None or utc[:4] == "9999":
        return "none", "未设补卡时限，一直可补"
    deadline = _parse_utc(utc)
    text_time = deadline.astimezone(TENANT_TZ).strftime("%m-%d %H:%M")
    if deadline <= now:
        return "expired", f"补卡时限已过（{text_time}）"
    remaining_hours = int((deadline - now).total_seconds() // 3600)
    remaining_text = "不到 1 小时" if remaining_hours == 0 else f"{remaining_hours} 小时"
    return "open", f"可补，截止 {text_time}（还有 {remaining_text}）"


def parse_makeup_deadline(utc: str | None) -> datetime | None:
    """补卡截止；未设时限（空或 9999 哨兵）返回 None。"""
    return None if (utc or "9999")[:4] == "9999" else _parse_utc(utc)


def earliest_makeup_deadline(rows: list[dict]) -> datetime | None:
    """这些异常日里最早的补卡截止；未设时限的不算，全都没有时返回 None。"""
    return min((d for r in rows if (d := parse_makeup_deadline(r.get("makeupDeadlineUtc")))), default=None)


# 月历格的严重度与格内文案，与前端 web/ 的 periods/-day-calendar.ts（daySeverity）
# 及 $code/-day-calendar-view.tsx（cellSummary）逐条对应：两边改一边，另一边要跟着改，否则 Agent 画的图和 HR 在网页上看到的颜色对不上
SEVERITY_TEXT: dict[str, str] = {
    "issue": "旷工 / 缺卡", "warning": "迟到 / 早退", "leave": "请假 / 外出 / 出差",
    "ok": "正常", "rest": "休息", "pending": "未核算", "none": "无数据",
}

_REST_KINDS = (1, 2, 3, 4, 5, "RestDay", "PublicHoliday", "CompanyHoliday", "CompensatoryRest", "PaidRestDay")


def day_severity(day: dict) -> str:
    # 越靠前越需要 HR 处理，先命中即返回，所以「既迟到又请假」算 warning
    names = _flag_names(day.get("issueFlags"))
    if names & {"MissingCheckIn", "MissingCheckOut", "Absent", "ShiftMismatch"}:
        return "issue"
    if names or (day.get("lateMinutes") or 0) > 0 or (day.get("earlyLeaveMinutes") or 0) > 0:
        return "warning"
    if any((day.get(k) or 0) > 0 for k in ("leaveMinutes", "outingMinutes", "businessTripMinutes")):
        return "leave"
    if day.get("kind") in _REST_KINDS:
        return "rest"
    if not day.get("calculated"):
        return "pending"
    return "ok"


def _sorted_segments(day: dict) -> list[dict]:
    return sorted(day.get("segments") or [], key=lambda s: s.get("index", 0))


def punch_span(day: dict) -> str | None:
    segs = _sorted_segments(day)
    if not segs:
        return None
    check_in, check_out = clock(segs[0].get("checkInLocal")), clock(segs[-1].get("checkOutLocal"))
    if not check_in and not check_out:
        return None
    return f"{check_in or '—'}–{check_out or '—'}"


def _absent_from_late(day: dict) -> bool:
    return (day.get("lateMinutes") or 0) == 0 and (day.get("absentMinutes") or 0) > 0 and punch_span(day) is not None


def _issue_summary(day: dict) -> str:
    fl = day.get("issueFlags")
    if has(fl, "ShiftMismatch"):
        return "班次不符"
    if has(fl, "Absent"):
        return f"旷工 {minutes(day.get('absentMinutes'))}" if (day.get("absentMinutes") or 0) > 0 else "旷工"
    if has(fl, "MissingCheckIn"):
        return "缺上班卡"
    if has(fl, "MissingCheckOut"):
        return "缺下班卡"
    if (day.get("lateMinutes") or 0) > 0:
        return f"迟到 {minutes(day.get('lateMinutes'))}"
    if (day.get("earlyLeaveMinutes") or 0) > 0:
        return f"早退 {minutes(day.get('earlyLeaveMinutes'))}"
    names = flags(fl)
    return names[0] if names else ""


def cell_summary(day: dict) -> str:
    severity = day_severity(day)
    if severity == "rest":
        overtime = day.get("overtimeMinutes") or 0
        if overtime > 0:
            # 普通休息日写星期几，法定假日、调休等写日子类别
            name = weekday(day["date"][:10]) if day.get("kind") in (1, "RestDay") and day.get("date") else label("day_kind", day.get("kind"))
            return f"{name}加班 {hours(overtime)}"
        return label("day_kind", day.get("kind"))
    if severity == "pending":
        return "未核算"
    if severity in ("issue", "warning"):
        return _issue_summary(day)
    if severity == "leave":
        # 三类可以同一天并存，格子只写时长最大的那项
        name, mins = max((("请假", day.get("leaveMinutes") or 0), ("外出", day.get("outingMinutes") or 0),
                          ("出差", day.get("businessTripMinutes") or 0)), key=lambda p: p[1])
        return f"{name} {hours(mins)}"
    return punch_span(day) or "正常"


def _missing_punch_line(day: dict) -> str:
    missing = [(pos, has(s.get("flags"), "MissingCheckIn"), has(s.get("flags"), "MissingCheckOut"))
               for pos, s in enumerate(_sorted_segments(day), start=1)]
    missing = [m for m in missing if m[1] or m[2]]
    if not missing:
        return ""
    if len(missing) > 1 or (missing[0][1] and missing[0][2]):
        return f"缺 {sum(int(i) + int(o) for _, i, o in missing)} 张卡"
    pos, missing_in, _ = missing[0]
    return f"第 {pos} 段{'缺上班卡' if missing_in else '缺下班卡'}"


def cell_detail(day: dict) -> str:
    if _absent_from_late(day):
        return "迟到超过容忍按步长计旷工"
    no_punch = all(not s.get("checkInLocal") and not s.get("checkOutLocal") for s in day.get("segments") or [])
    if has(day.get("issueFlags"), "Absent") and no_punch:
        return "全天未打卡"
    missing = _missing_punch_line(day)
    if missing:
        # 缺卡但工时照算：只写缺卡会被读成这天没算工时
        work = day.get("totalWorkMinutes") or 0
        return f"工时 {hours(work)} · {missing}" if work > 0 else missing
    span = punch_span(day)
    return span if span is not None and span != cell_summary(day) else ""


_CORRECTED_METRICS = (("迟到", "lateMinutes"), ("早退", "earlyLeaveMinutes"), ("旷工", "absentMinutes"), ("工时", "totalWorkMinutes"))


def is_active_correction(c: dict) -> bool:
    return c.get("status") in (0, "Active")


def is_confirm_correction(c: dict) -> bool:
    return c.get("kind") in (4, "Confirm")


def is_confirm_schedule_correction(c: dict) -> bool:
    return c.get("kind") in (5, "ConfirmSchedule")


def is_clerk_correction(c: dict) -> bool:
    return c.get("kind") in (7, "ClerkDay")


def clerk_correction(day: dict) -> dict | None:
    """这天生效的「以文员为准」纠正；没有就是 None。"""
    return next((c for c in day.get("corrections") or [] if is_clerk_correction(c) and is_active_correction(c)), None)


def review_state(day: dict) -> str | None:
    """这天的复核状态：corrected（数字被改过）/ confirmed（只确认无误、数字没动）/ None。两者并存时已纠正优先。"""
    active = [c for c in day.get("corrections") or [] if is_active_correction(c)]
    # 确认排班总与一条确认一起写，本身不算复核：确认被系统撤销后这天回到未复核，与网页、后端同一口径
    if day.get("correctionId") or any(not is_confirm_correction(c) and not is_confirm_schedule_correction(c) for c in active):
        return "corrected"
    return "confirmed" if any(is_confirm_correction(c) for c in active) else None


def is_corrected(day: dict) -> bool:
    return review_state(day) == "corrected"


def is_confirmed(day: dict) -> bool:
    return review_state(day) == "confirmed"


def active_confirmation(day: dict) -> dict | None:
    """这天生效的确认无误记录；已纠正的天没有。"""
    if not is_confirmed(day):
        return None
    return next(c for c in day["corrections"] if is_confirm_correction(c) and is_active_correction(c))


def corrected_from(day: dict) -> str | None:
    """纠正前的原算值，只取第一个与生效值不同的指标。"""
    raw = day.get("rawFigures") or {}
    for name, key in _CORRECTED_METRICS:
        before = raw.get(key)
        if before is not None and before != (day.get(key) or 0):
            return f"{name} {minutes(before)}"
    return None
