"""某人某个月逐日的格子与月历表：「查看某月考勤」的月历部分，卡片与不显示卡片时的表都从这里出。"""
from datetime import date, timedelta

from .backend import HrcApi
from .days import (SEVERITY_TEXT, cell_detail, cell_summary, corrected_from, day_severity, flags, review_state,
                    punch_span, weekday)
from .labels import label
from .schedule_source import OVERRIDE_NOTE, OVERRIDES, schedule_sources

ORDER = ("issue", "warning", "leave", "ok", "rest", "pending", "none")
_EMOJI = {"issue": "🔴", "warning": "🟠", "leave": "🔵", "ok": "✅", "rest": "💤", "pending": "❔", "none": "⚪"}


def cell(iso: str, day: dict | None) -> dict:
    if day is None:
        return {"date": iso, "weekday": weekday(iso), "status": "none", "summary": "", "detail": "",
                "weekendWorkday": False}
    severity = day_severity(day)
    # 跨日纠正会覆盖到周末，休息日没有结论可纠正，标了只是噪音
    state = review_state(day) if severity != "rest" else None
    corrected = state == "corrected"
    # 周末格里出现旷工或请假，HR 和模型都会先当成休息日被误判，所以点明这天排了班
    weekend_workday = (severity in ("issue", "warning", "leave") and date.fromisoformat(iso).isoweekday() >= 6
                       and label("day_kind", day.get("kind")) == "工作日")
    return {
        "date": iso,
        "weekday": weekday(iso),
        "status": severity,
        "weekendWorkday": weekend_workday,
        "summary": cell_summary(day),
        "detail": cell_detail(day),
        "dayKind": label("day_kind", day.get("kind")),
        "shift": day.get("shiftName"),
        "punchSpan": punch_span(day),
        # 按实际打卡配好的日 / 夜（后端按整月打卡算），不看排班；配不上对的天为空
        "actualShift": _ACTUAL_LABEL.get((day.get("actualShift") or {}).get("label")),
        "actualSpan": _actual_span(day.get("actualShift")),
        "flags": flags(day.get("issueFlags")),
        "workMinutes": day.get("totalWorkMinutes") or 0,
        "lateMinutes": day.get("lateMinutes") or 0,
        "earlyLeaveMinutes": day.get("earlyLeaveMinutes") or 0,
        "absentMinutes": day.get("absentMinutes") or 0,
        "leaveMinutes": day.get("leaveMinutes") or 0,
        "outingMinutes": day.get("outingMinutes") or 0,
        "businessTripMinutes": day.get("businessTripMinutes") or 0,
        "overtimeMinutes": day.get("overtimeMinutes") or 0,
        "corrected": corrected,
        "confirmed": state == "confirmed",
        "correctedFrom": corrected_from(day) if corrected else None,
        "hireDayExempt": bool(day.get("hireDayExempt")),
    }


_ACTUAL_LABEL = {0: "日", 1: "夜"}


def _actual_span(actual: dict | None) -> str | None:
    if not actual or not actual.get("startLocal") or not actual.get("endLocal"):
        return None
    offset = actual.get("endDayOffset") or 0
    return f"{actual['startLocal']}–{actual['endLocal']}" + (f"+{offset}" if offset else "")


def override_line(cells: list[dict], unavailable: bool) -> str:
    """表格照原样贴，例外排班定的日子另起一行列在表下。"""
    if unavailable:
        return "\n排班来源没取到，看不出哪些天是例外排班定的。"
    days = [c for c in cells if c["scheduleSource"] in OVERRIDES]
    if not days:
        return ""
    return "\n按例外排班（排班覆盖）定的日子：" + "、".join(f"{_md(c['date'])}（{c['scheduleSource']}）" for c in days) + f"；{OVERRIDE_NOTE}。"


def dates(view: dict, days: list[dict]) -> list[str]:
    p = view.get("period") or {}
    start, end = p.get("dateFrom"), p.get("dateTo")
    if not start or not end:
        known = sorted(d["date"] for d in days)
        if not known:
            return []
        start, end = known[0], known[-1]
    d0, d1 = date.fromisoformat(start[:10]), date.fromisoformat(end[:10])
    return [(d0 + timedelta(days=i)).isoformat() for i in range((d1 - d0).days + 1)]


def _review_mark(c: dict) -> str:
    return "（已纠正）" if c.get("corrected") else "（确认无误）" if c.get("confirmed") else ""


def _cell_text(c: dict, first: bool) -> str:
    d = date.fromisoformat(c["date"])
    # 跨月周期只靠日号会看错月份，所以周期首日和每月 1 日带上月份
    parts = [f"{d.month}/{d.day}" if first or d.day == 1 else str(d.day), _EMOJI[c["status"]]]
    if c.get("actualShift"):
        parts.append(c["actualShift"])
    status, summary = c["status"], c["summary"]
    # 正常日不写打卡区间、普通休息日不写字，表才窄，异常才跳得出来
    if status not in ("ok", "none") and not (status == "rest" and summary == "休息日") and summary:
        if c["weekendWorkday"]:
            summary = "上班日 · " + summary
        parts.append(summary)
    # 工作日加班附在格子末尾；休息日加班已写在结论里
    if status != "rest" and c.get("overtimeMinutes", 0) > 0:
        parts.append(f"加 {round(c['overtimeMinutes'] / 60, 1):g}h")
    return " ".join(parts) + _review_mark(c)


def table(cells: list[dict]) -> str:
    rows = ["| 一 | 二 | 三 | 四 | 五 | 六 | 日 |", "|---|---|---|---|---|---|---|"]
    week = [""] * (date.fromisoformat(cells[0]["date"]).isoweekday() - 1)
    for i, c in enumerate(cells):
        week.append(_cell_text(c, i == 0))
        if len(week) == 7:
            rows.append("| " + " | ".join(week) + " |")
            week = []
    if week:
        week += [""] * (7 - len(week))
        rows.append("| " + " | ".join(week) + " |")
    legend = " · ".join(f"{_EMOJI[k]} {SEVERITY_TEXT[k]}" for k in ORDER)
    # 表前后的空行不能省：前面没有，部分渲染器不认表；后面没有，图例会被吞成表的一行
    return "\n\n" + "\n".join(rows) + (f"\n\n图例：{legend}\n"
            "同一天有几种情况时，格子只写最需要处理的那一项。这张表请原样贴出，不要改日期和数字；"
            "格子以外的原因不要推测，某天的完整情况与为什么这么判用 hrc_explain_day 查。")


def _md(iso: str) -> str:
    d = date.fromisoformat(iso)
    return f"{d.month}/{d.day}"


async def build(api: HrcApi, token: str, employee_id: str, view: dict) -> tuple[list[dict], bool]:
    """周期内每一天一格，带排班来源。返回 (格子, 排班来源是否没取到)。"""
    days = view.get("days") or []
    by_date = {d["date"][:10]: d for d in days}
    cells = [cell(iso, by_date.get(iso)) for iso in dates(view, days)]
    if not cells:
        return [], False
    sources = await schedule_sources(api, token, employee_id, cells[0]["date"], cells[-1]["date"])
    for c in cells:
        c["scheduleSource"] = None if sources is None else sources.get(c["date"])
    return cells, sources is None


def calendar_structured(cells: list[dict]) -> dict:
    return {"firstWeekday": date.fromisoformat(cells[0]["date"]).isoweekday(), "legend": dict(SEVERITY_TEXT),
            "counts": {k: sum(1 for c in cells if c["status"] == k) for k in ORDER}, "days": cells}


def count_line(cells: list[dict]) -> str:
    counts = {k: sum(1 for c in cells if c["status"] == k) for k in ORDER}
    return f"共 {len(cells)} 天：" + "、".join(f"{SEVERITY_TEXT[k]} {counts[k]} 天" for k in ORDER if counts[k]) + "。"
