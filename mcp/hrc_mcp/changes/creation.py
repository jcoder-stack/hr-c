from ..labels import label, options, parse_label as _parse_label
from . import ChangeKind, PreviewResult, register, resolve
from . import config, examples, shift_check
from . import pattern as patterns
from .config import CLOCK_WRITINGS, GROUP_FIELDS, SHIFT_FIELDS, SETTLEMENT_OPTIONS, parse_clock
from ..config_text import hm
from ..tools.describe.common import today

_WORD = {"shift_type": "班次类型", "work_pattern": "排班模式", "settlement_mode": "核算方式"}


def parse_label(kind: str, text) -> int:
    """写错的枚举值是 HR 要改的内容，不是缺参数：列出可选值让 HR 重说。"""
    try:
        return _parse_label(kind, text)
    except KeyError:
        choices = SETTLEMENT_OPTIONS if kind == "settlement_mode" else " / ".join(options(kind))
        raise resolve.ResolveError(f"{_WORD.get(kind, kind)}「{text}」不认识，可选：{choices}。") from None


def _clock(value, word: str) -> str | None:
    if value is None:
        return None
    try:
        return parse_clock(value)
    except ValueError:
        raise resolve.ResolveError(f"{word}「{value}」认不出，{CLOCK_WRITINGS}。") from None


def _range_or_unset(word: str, start: str | None, end: str | None) -> str:
    return f"{word} {hm(start)}–{hm(end)}" if start and end else f"{word} 未设"


def _require_tolerance(p: dict, key: str, word: str) -> int:
    value = p.get(key)
    if value is None:
        raise resolve.ResolveError(f"{word}容差没给：0 表示零容忍，不是不设，请明确要几分钟")
    return value


def _shift_field_lines(body: dict) -> list[str]:
    segs = body["segments"]
    seg_text = "、".join(f"{hm(s['start'])}–{hm(s['end'])}" for s in segs) if segs else "未设"
    return [
        f"编码 {body['code']}",
        f"名称 {body['name']}",
        f"类型 {label('shift_type', body['type'])}",
        f"迟到容差 {body['lateToleranceMinutes']} 分",
        f"早退容差 {body['earlyLeaveToleranceMinutes']} 分",
        f"打卡段 {seg_text}",
        _range_or_unset("弹性到岗", body["flexInStart"], body["flexInEnd"]),
        f"净工时 {body['workDurationMinutes']} 分" if body["workDurationMinutes"] is not None else "净工时 未设",
        _range_or_unset("午休", body["lunchStart"], body["lunchEnd"]),
        f"班内休息 {config.breaks_text(body['restBreaks'])}",
        _range_or_unset("打卡窗口", body["punchWindowStart"], body["punchWindowEnd"]),
        f"加班起算时刻 {hm(body['overtimeStartTime']) if body['overtimeStartTime'] else '未设'}",
        f"要求打卡次数 {body['requiredPunchCount']}" if body["requiredPunchCount"] is not None else "要求打卡次数 未设",
    ]


_SHIFT_CLOCKS = {"flex_in_start": ("flexInStart", "弹性到岗"), "flex_in_end": ("flexInEnd", "弹性到岗"), "lunch_start": ("lunchStart", "午休"), "lunch_end": ("lunchEnd", "午休"),
                 "punch_window_start": ("punchWindowStart", "打卡窗口"), "punch_window_end": ("punchWindowEnd", "打卡窗口"), "overtime_start_time": ("overtimeStartTime", "加班起算时刻")}
_SHIFT_PLAIN = {"late_tolerance_minutes": "lateToleranceMinutes", "early_leave_tolerance_minutes": "earlyLeaveToleranceMinutes",
                "required_punch_count": "requiredPunchCount", "work_duration_minutes": "workDurationMinutes"}


async def preview_shift_create(api, token, p, periods):
    """给了 like 就以那个班次今天在用的一版为底，没给的项照抄；类型不同不能照抄。"""
    base = await api.get_shift(token, (await resolve.shift(api, token, str(p["like"])))["id"]) if p.get("like") else None
    shift_type = parse_label("shift_type", p["type"]) if base is None or "type" in p else base["type"]
    if base is not None and label("shift_type", shift_type) != label("shift_type", base["type"]):
        raise resolve.ResolveError(f"「{base['name']}」是{label('shift_type', base['type'])}，不能照着它建{label('shift_type', shift_type)}")
    late = p["late_tolerance_minutes"] if base is not None and "late_tolerance_minutes" in p else base["lateToleranceMinutes"] if base is not None else _require_tolerance(p, "late_tolerance_minutes", "迟到")
    early = p["early_leave_tolerance_minutes"] if base is not None and "early_leave_tolerance_minutes" in p else base["earlyLeaveToleranceMinutes"] if base is not None else _require_tolerance(p, "early_leave_tolerance_minutes", "早退")
    body = {k: base.get(k) if base is not None else None for k in SHIFT_FIELDS}
    body.update(code=p["code"], name=p["name"], type=shift_type, recalculateAfterSave=False, restBreaks=body["restBreaks"] or [])
    if "rest_breaks" in p:
        try:
            body["restBreaks"] = config.parse_breaks(p["rest_breaks"])
        except ValueError:
            raise resolve.ResolveError(f"班内休息要写成 [{{start, end}}, …]，时刻{CLOCK_WRITINGS}。") from None
    for key, dto in _SHIFT_PLAIN.items():
        if key in p:
            body[dto] = p[key]
    for key, (dto, word) in _SHIFT_CLOCKS.items():
        if key in p:
            body[dto] = _clock(p[key], word)
    body.update(lateToleranceMinutes=late, earlyLeaveToleranceMinutes=early)
    if base is None or "segments" in p:
        body["segments"] = [{"index": i, "start": _clock(s["start"], "打卡段上班"), "end": _clock(s["end"], "打卡段下班")} for i, s in enumerate(p.get("segments") or [])]
    await shift_check.check(api, token, body)
    head = f"照着「{base['name']}」今天在用的规则建。\n" if base is not None else ""
    shown = examples.shift_only(body)
    text = "影响面为空：新班次还没有任何考勤组用它。\n" + head + "\n".join(_shift_field_lines(body)) + (f"\n{shown}" if shown else "")
    return PreviewResult(text, {"body": body, "needsRecalculation": False, "emptyImpact": True}, {"body": body})


async def execute_shift_create(api, token, payload):
    return await api.create_shift(token, payload["body"])


def _absence_line(word: str, grace, step) -> str:
    if grace is None and step is None:
        return f"{word} 未设（不折算）"
    grace_text = f"{grace} 分钟" if grace is not None else "未设"
    step_text = f"{step} 分钟" if step is not None else "未设"
    return f"{word} 宽限 {grace_text}，步长 {step_text}"


def _group_field_lines(body: dict, names: dict[str, str], calendars: dict[str, str]) -> list[tuple[str, str]]:
    deadline, code = body["makeupDeadlineHours"], body["holidayCalendarCode"]
    rules = body["overtimeRules"]
    return [
        ("code", f"编码 {body['code']}"),
        ("name", f"名称 {body['name']}"),
        *((f"pattern{i}", line) for i, line in enumerate(patterns.lines(body["workPattern"], names))),
        ("match", f"按打卡匹配班次 {config._match_text(body['shiftMatch'], names)}"),
        ("calendar", f"节假日日历 {(f'{calendars[code]}（{code}）' if code in calendars else code) or '未设（按当年默认日历）'}"),
        ("settlement", f"核算方式 {label('settlement_mode', body['settlementMode']) if 'settlementMode' in body else '未指定，按系统默认'}"),
        ("makeup", f"补卡时限 {f'{deadline} 小时' if deadline is not None else '未设（不限制）'}"),
        ("late", _absence_line("迟到折算旷工", body["lateAbsenceGraceMinutes"], body["lateAbsenceStepMinutes"])),
        ("early", _absence_line("早退折算旷工", body["earlyLeaveAbsenceGraceMinutes"], body["earlyLeaveAbsenceStepMinutes"])),
        ("issues", f"生成异常 {('是' if body['generateIssues'] else '否') if 'generateIssues' in body else '未指定，按系统默认'}"),
        ("overtime", f"统计加班 {'开' if body['overtimeEnabled'] else '关'}，{'加班规则：' + config._rules_text(rules) if rules else '没有加班规则'}"),
    ]


_DIRECT = {"makeup_deadline_hours": "makeupDeadlineHours", "late_absence_grace_minutes": "lateAbsenceGraceMinutes", "late_absence_step_minutes": "lateAbsenceStepMinutes",
           "early_leave_absence_grace_minutes": "earlyLeaveAbsenceGraceMinutes", "early_leave_absence_step_minutes": "earlyLeaveAbsenceStepMinutes",
           "generate_issues": "generateIssues", "overtime_enabled": "overtimeEnabled"}
_EMPTY = {"holidayCalendarCode": None, "makeupDeadlineHours": None, "lateAbsenceGraceMinutes": None, "lateAbsenceStepMinutes": None, "earlyLeaveAbsenceGraceMinutes": None,
          "earlyLeaveAbsenceStepMinutes": None, "overtimeEnabled": False, "overtimeRules": [], "shiftMatch": None}


async def preview_group_create(api, token, p, periods):
    """给了 like 就以那个组今天在用的一版为底，没给的项照抄；不给 like 时没说的一律是「没有这条规则」。"""
    code, name = p["code"], p["name"]
    if "like" not in p and "pattern" not in p:
        raise KeyError("pattern")
    if "settlement_mode" in p:
        parse_label("settlement_mode", p["settlement_mode"])
    if (bad := config._check_group_values({k: p[k] for k in ("overtime_rules", "overtime_enabled", "generate_issues") if k in p})) is not None:
        return bad
    base = await api.get_group(token, (await resolve.group(api, token, str(p["like"])))["id"]) if p.get("like") else None
    body = {**_EMPTY, **({k: base.get(k) for k in GROUP_FIELDS} if base else {})}
    body.update(code=code, name=name, recalculateAfterSave=False)
    body["workPattern"] = (await patterns.build(api, token, base.get("workPattern") if base else None, p)
                           if base is None or set(patterns.PATTERN_KEYS) & set(p) else base["workPattern"])
    for key, dto in _DIRECT.items():
        if key in p:
            body[dto] = p[key]
    if "settlement_mode" in p:
        body["settlementMode"] = parse_label("settlement_mode", p["settlement_mode"])
    if "overtime_rules" in p:
        body["overtimeRules"] = config.parse_overtime_rules(p["overtime_rules"])
    if "shift_match" in p:
        match = await config._parse_match(api, token, p["shift_match"])
        if isinstance(match, PreviewResult):
            return match
        body["shiftMatch"] = match
    calendars: dict[str, str] = {}
    if p.get("holiday_calendar_code") is not None:
        listed = await api.list_calendars(token)
        calendars = config._calendar_names(listed)
        body["holidayCalendarCode"] = config._calendar_code(listed, str(p["holiday_calendar_code"]))
    elif "holiday_calendar_code" in p:
        body["holidayCalendarCode"] = None
    shifts = await api.list_shifts(token)
    names = {s["id"]: s.get("name") or s.get("code") for s in shifts}
    if (bad := config._default_shift_problem(body, names)) is not None:
        return bad
    if (bad := config.overtime_problem(body, shifts)) is not None:
        return bad
    fields = _group_field_lines(body, names, calendars)
    head = "影响面为空：新考勤组还没有任何人被分配进来。\n"
    if base:
        # 生成异常、核算方式在底版里总有值，逐行比较即可知道这次与底版有哪些不同
        old = {k: line for k, line in _group_field_lines({**_EMPTY, **{f: base.get(f) for f in GROUP_FIELDS}}, names, calendars) if k not in ("code", "name")}
        differ = [line for k, line in fields if k not in ("code", "name") and old.get(k) != line]
        head += f"照着「{base['name']}」今天在用的规则建，与它不同的：{'；'.join(differ) if differ else '没有，除编码与名称外全部照抄'}。\n"
    extra = await examples.effect(api, token, body, shifts, examples.start_day(None, today()))
    text = head + "\n".join(line for _, line in fields) + (f"\n{extra}" if extra else "")
    return PreviewResult(text, {"body": body, "needsRecalculation": False, "emptyImpact": True}, {"body": body})


async def execute_group_create(api, token, payload):
    return await api.create_group(token, payload["body"])


register(ChangeKind("shift_create", "Attendance.Shifts.Create", preview_shift_create, execute_shift_create,
                    "code, name, like?（照着哪个现有班次建，由 HR 指定；没给的项照抄它）, type?（固定班/弹性班/自由打卡；没有 like 时必填）, late_tolerance_minutes?/early_leave_tolerance_minutes?（没有 like 时必填，0=零容忍）, "
                    "segments?（固定班必填，[{start,end}]）, flex_in_start?/flex_in_end?/work_duration_minutes?（弹性班三项必填，且 required_punch_count 必填 2 或 4）, "
                    "lunch_start?/lunch_end?（只有一个打卡段且净工时超过标准工作日时必填）, rest_breaks?（班内休息，只有固定班，[{start,end}]；不打卡、不计工时）, punch_window_start?/punch_window_end?, overtime_start_time?, required_punch_count?（各时刻 HH:mm，次日写「次日HH:mm」）"))
register(ChangeKind("attendance_group_create", "Attendance.AttendanceGroups.Create", preview_group_create, execute_group_create,
                    "code, name, like?（照着哪个现有考勤组建，由 HR 指定；没给的项照抄它）, pattern?（周固定/大小周/循环/轮换；没有 like 时必填）, shift?（周固定/大小周必填）, "
                    "rest_days?（除循环外必填，[]=一天都不休）, alt_rest_days?（大小周必填）, anchor_date?（除周固定外必填，大小周/轮换要是周一）, "
                    "sequence?（循环逐日写班次名或「休」，轮换写班次顺序）, rotation_weeks?（轮换必填）, "
                    "shift_match?（[{shift, start, end}]，时段由 HR 给）, overtime_enabled?, overtime_rules?（写法同 attendance_group_update）, "
                    "holiday_calendar_code?（日历名称或编码）, settlement_mode?（系统核算/全勤推定/人工核算）, makeup_deadline_hours?, late_absence_grace_minutes?/late_absence_step_minutes?, "
                    "early_leave_absence_grace_minutes?/early_leave_absence_step_minutes?, generate_issues?。企微规则名对到哪个组在【配置】→【企微规则对应】页登记"))
