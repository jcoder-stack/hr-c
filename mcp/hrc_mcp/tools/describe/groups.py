from ...backend import BackendError, HrcApi
from ...config_text import hm, ladder
from ...labels import label
from .. import ToolOutcome
from .common import listing, name_filter, version_text, versions

NOUN = "考勤组"
WEEKDAY = {0: "日", 1: "一", 2: "二", 3: "三", 4: "四", 5: "五", 6: "六", "Sunday": "日", "Monday": "一", "Tuesday": "二", "Wednesday": "三", "Thursday": "四", "Friday": "五", "Saturday": "六"}


def _days(days) -> list[str]:
    return [WEEKDAY.get(d, str(d)) for d in days or []]


def _row(g: dict, shifts: dict[str, str], calendars: dict[str, str]) -> dict:
    wp = g.get("workPattern") or {}
    code = g.get("holidayCalendarCode")
    return {"id": g["id"], "code": g.get("code"), "name": g.get("name"), "active": g.get("isActive"), "pattern": label("work_pattern", wp.get("type")),
            "shift": shifts.get(wp.get("shiftId") or "", None), "restDays": _days(wp.get("restDays")),
            "altRestDays": _days(wp.get("altRestDays")), "anchorDate": wp.get("anchorDate"), "alternating": wp.get("type") in (1, "AlternatingWeekly"),
            "sequence": [shifts.get(i, "未知班次") if i else "休" for i in wp.get("sequence") or []], "rotationWeeks": wp.get("rotationWeeks"),
            "calendarCode": code, "calendar": calendars.get(code) or code if code else None, "settlementMode": label("settlement_mode", g.get("settlementMode")),
            "makeupDeadlineHours": g.get("makeupDeadlineHours"), "lateAbsenceGraceMinutes": g.get("lateAbsenceGraceMinutes"), "lateAbsenceStepMinutes": g.get("lateAbsenceStepMinutes"),
            "earlyLeaveAbsenceGraceMinutes": g.get("earlyLeaveAbsenceGraceMinutes"), "earlyLeaveAbsenceStepMinutes": g.get("earlyLeaveAbsenceStepMinutes"),
            "shiftMatch": [{"shift": shifts.get(c.get("shiftId") or "", None), "from": hm(c.get("windowStart")), "to": hm(c.get("windowEnd"))}
                           for c in (g.get("shiftMatch") or {}).get("candidates") or []],
            "rulesEffectiveFrom": g.get("rulesEffectiveFrom"), "versions": versions(g),
            "overtimeRules": [_overtime_row(o) for o in g.get("overtimeRules") or []],
            "overtimeEnabled": bool(g.get("overtimeEnabled")), "monthlyOvertimeCapMinutes": g.get("monthlyOvertimeCapMinutes"), "generateIssues": g.get("generateIssues")}


def _overtime_row(o: dict) -> dict:
    return {"category": label("day_kind_category", o.get("category")), "compensation": label("overtime_compensation", o.get("compensation")),
            "multiplier": o.get("multiplier"), "roundingMinutes": o.get("roundingMinutes"),
            "roundingMode": label("rounding_mode", o.get("roundingMode")) if o.get("roundingMinutes") else None, "dailyCapMinutes": o.get("dailyCapMinutes"),
            "minimumMinutes": o.get("minimumMinutes"), "roundingToleranceMinutes": o.get("roundingToleranceMinutes")}


def _overtime_text(o: dict) -> str:
    multiplier = f"{float(o['multiplier']):g}" if o["multiplier"] is not None else "未设"
    cap = f"单日上限 {o['dailyCapMinutes']} 分钟" if o["dailyCapMinutes"] is not None else "单日上限未设"
    if o["roundingMinutes"]:
        mode = f"（{o['roundingMode']}）" if o["roundingMode"] else "（取整方式没读到）"
        places = {60: "精确到 1 小时", 30: "精确到半小时", 6: "精确到 0.1 小时"}.get(o["roundingMinutes"])
        rounding = f"{places}{mode}" if places else f"取整 {o['roundingMinutes']} 分钟{mode}"
        if o.get("roundingToleranceMinutes"):
            rounding += f"、差 {o['roundingToleranceMinutes']} 分钟以内算满"
    else:
        rounding = "不取整"
    minimum = f"起步 {o['minimumMinutes']} 分钟、" if o.get("minimumMinutes") else ""
    return f"{o['category']} {o['compensation']} {multiplier} 倍、{minimum}{rounding}、{cap}"


def _overtime_parts(r: dict) -> list[tuple[str, str]]:
    rules = "加班规则：" + "；".join(_overtime_text(o) for o in r["overtimeRules"]) if r["overtimeRules"] else "没有加班规则"
    cap = f"月加班上限 {r['monthlyOvertimeCapMinutes']} 分钟" if r["monthlyOvertimeCapMinutes"] is not None else "月加班上限未设"
    issues = {True: "生成异常", False: "不生成异常"}.get(r["generateIssues"], "是否生成异常没读到")
    switch = "按班次加班起算时刻统计加班工时，取整步长、取整方式、取整容忍、起步、单日上限参与；倍率、补偿方式、月加班上限不参与" if r["overtimeEnabled"] else "不统计加班"
    return [("overtimeSwitch", f"加班：{switch}"), ("overtime", rules), ("cap", cap), ("issues", issues)]


def _rest_text(r: dict) -> str:
    if r["pattern"] == "循环":
        return f"逐日循环 {'、'.join(r['sequence']) or '未设'}，从 {r['anchorDate'] or '未设'} 算第一天"
    if r["pattern"] == "轮换":
        return (f"轮换顺序 {'、'.join(r['sequence']) or '未设'}，每 {r['rotationWeeks'] or '未设'} 周换班，从 {r['anchorDate'] or '未设'} 那周起算，"
                f"休息日 {'、'.join(r['restDays']) or '无'}")
    if not r["alternating"]:
        return f"休息日 {'、'.join(r['restDays']) or '无'}"
    anchor = f"以 {r['anchorDate']} 所在周为起算周" if r["anchorDate"] else "起算周未设"
    return f"起算周休 {'、'.join(r['restDays']) or '无'}，下一周休 {'、'.join(r['altRestDays']) or '无'}，逐周交替，{anchor}"


async def _calendar_names(api: HrcApi, token: str) -> dict[str, str]:
    """编码到名称；同编码按年份有多本时，名称不同就都列出。读不到就回落成编码，不影响主体输出。"""
    try:
        rows = await api.list_calendars(token)
    except BackendError:
        return {}
    names: dict[str, list[str]] = {}
    for c in sorted(rows, key=lambda c: c.get("year") or 0, reverse=True):
        if c.get("code") and c.get("name") and c["name"] not in names.setdefault(c["code"], []):
            names[c["code"]].append(c["name"])
    return {code: "、".join(v) for code, v in names.items()}


def _match_text(r: dict) -> str:
    if not r["shiftMatch"]:
        return ""
    return "，按打卡匹配班次：" + "、".join(f"{c['shift'] or '未知班次'} {c['from']}–{c['to']}" for c in r["shiftMatch"]) + f"（没有能定班的上班卡按「{r['shift'] or '未配'}」）"


def _head(r: dict) -> str:
    return (f"{r['name']}（{r['code']}，{'在用' if r['active'] else '停用'}）{version_text(r)}：{r['pattern']}，班次「{r['shift'] or '未配'}」{_match_text(r)}，{_rest_text(r)}，"
            f"日历 {r['calendar'] or '未配'}，{r['settlementMode']}")


def _parts(r: dict) -> list[tuple[str, str]]:
    """可以跨组合并的几项：各组都一样时只说一次，免得每行重复同一串「未设」。"""
    late = ladder(r["lateAbsenceGraceMinutes"], r["lateAbsenceStepMinutes"]).replace("宽限", "迟到宽限", 1)
    early = ladder(r["earlyLeaveAbsenceGraceMinutes"], r["earlyLeaveAbsenceStepMinutes"])
    makeup = f"补卡时限 {r['makeupDeadlineHours']} 小时" if r["makeupDeadlineHours"] is not None else "未设补卡时限"
    return [("late", f"迟到折算旷工：{late}"), ("early", f"早退折算旷工：{early}"), ("makeup", makeup), *_overtime_parts(r)]


def _lines(rows: list[dict]) -> tuple[list[str], str]:
    parts = [_parts(r) for r in rows]
    shared = {k for k, text in parts[0] if all(dict(p)[k] == text for p in parts[1:])} if len(rows) > 1 else set()
    lines = [_head(r) + "".join(f"；{text}" for k, text in p if k not in shared) for r, p in zip(rows, parts)]
    common = f"这 {len(rows)} 个组都一样：" + "；".join(text for k, text in parts[0] if k in shared) + "。" if shared else ""
    return lines, common


async def read(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    query = arguments.get("query") or ""
    match = name_filter(query)
    shifts = {s["id"]: s.get("name") for s in await api.list_shifts(token)}
    calendars = await _calendar_names(api, token)
    rows = [_row(g, shifts, calendars) for g in await api.list_groups(token) if match(g.get("name"), g.get("code"))]
    lines, common = _lines(rows) if rows else ([], "")
    if len(rows) == 1:
        from ...changes import versions as rule_versions
        rows[0]["versionChanges"] = await rule_versions.history(api, token, "group", rows[0])
        lines += rows[0]["versionChanges"]
    return listing("groups", NOUN, query, rows, lines, note=common or None)
