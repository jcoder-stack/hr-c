"""人工纠正的 change_kind：补打卡、作废打卡、补假勤单、豁免当天判定、确认无误，以及作废其中任意一条。
每一种都先打后端的纠正预览端点，把改前改后逐日摆给 HR 看；没有一天发生变化就直接拒绝提交，
避免留下一条不产生任何效果、日后没人看得懂为什么存在的记录。"""

from datetime import date as _date, datetime

from ..days import FLAGS, TENANT_TZ
from ..days import flags as day_flags
from ..labels import label, options, reverse
from ..periods import local_date
from ..tools.find_employee import _account
from . import ChangeKind, PreviewResult, register, resolve
from .render import render_correction_preview

PERMISSION = "Attendance.Corrections.Create"
REVOKE_PERMISSION = "Attendance.Corrections.Revoke"
MIN_REASON_LENGTH = 5

_EXCUSE_BITS = {zh: bit for bit, _, zh in FLAGS}
_EXCUSE_HINT = "、".join(zh for _, _, zh in FLAGS)


def _check_reason(reason: str | None) -> str:
    text = (reason or "").strip()
    if len(text) < MIN_REASON_LENGTH:
        raise resolve.ResolveError(f"理由至少 {MIN_REASON_LENGTH} 个字，要写清为什么这样纠正")
    return text


def _enum(kind: str, zh: str | None, noun: str) -> int:
    hint = "、".join(options(kind))
    if not zh:
        raise resolve.ResolveError(f"{noun}必须给一个，可选：{hint}")
    try:
        return reverse(kind, zh)
    except KeyError:
        raise resolve.ResolveError(f"不认识的{noun}「{zh}」，可选：{hint}") from None


def _local_time(utc_iso: str) -> str:
    return datetime.fromisoformat(utc_iso.replace("Z", "+00:00")).astimezone(TENANT_TZ).strftime("%H:%M")


def _camel(fields: dict) -> dict:
    # 提交走表单用 PascalCase（后端 [FromForm] 按 C# 属性名绑定），预览走 JSON 用后端默认的 camelCase；
    # 两处字段名只差首字母大小写，从同一份字段表派生，不留第二份要手动对齐的映射
    return {k[0].lower() + k[1:]: v for k, v in fields.items()}


async def _run_preview(api, token, emp: dict, fields: dict) -> tuple[str, dict, dict]:
    preview = await api.preview_correction(token, _camel(fields))
    text, structured = render_correction_preview(preview, {"name": emp["name"], "account": _account(emp)})
    return text, structured, preview


async def _finish(api, token, emp: dict, fields: dict) -> PreviewResult:
    text, structured, _ = await _run_preview(api, token, emp, fields)
    if structured["changedCount"] == 0:
        return PreviewResult(text, structured, {"fields": fields}, block_reason="refused")
    return PreviewResult(text, structured, {"fields": fields})


async def execute_correction(api, token, payload):
    return await api.create_correction(token, payload["fields"])


async def preview_add_punch(api, token, p, periods):
    emp = await resolve.employee(api, token, p["employee"])
    reason = _check_reason(p.get("reason"))
    punch_kind = _enum("punch_kind", p.get("punch_kind") or "上下班卡", "打卡种类")
    d = p["date"]
    fields = {"EmployeeId": emp["id"], "Kind": 0, "DateFrom": d, "DateTo": d, "Reason": reason,
              "PunchAtLocal": f"{d}T{p['time']}:00", "PunchKind": punch_kind}
    return await _finish(api, token, emp, fields)


async def preview_void_punch(api, token, p, periods):
    emp = await resolve.employee(api, token, p["employee"])
    reason = _check_reason(p.get("reason"))
    d = p["date"]
    punches = await api.list_punches(token, emp["id"], d, d)
    timed = [(_local_time(pk["punchTimeUtc"]), pk) for pk in punches]
    matches = [pk for t, pk in timed if t == p["time"]]
    if not matches:
        seen = "、".join(sorted({t for t, _ in timed})) or "没有任何打卡"
        raise resolve.ResolveError(f"这天没有 {p['time']} 的打卡，当天的打卡时刻有：{seen}")
    if len(matches) > 1:
        raise resolve.ResolveError(f"这天 {p['time']} 有 {len(matches)} 张打卡，我不替你挑，请换一个能唯一定位的时刻")
    fields = {"EmployeeId": emp["id"], "Kind": 1, "DateFrom": d, "DateTo": d, "Reason": reason, "PunchId": matches[0]["id"]}
    return await _finish(api, token, emp, fields)


async def preview_add_request(api, token, p, periods):
    emp = await resolve.employee(api, token, p["employee"])
    reason = _check_reason(p.get("reason"))
    request_kind = _enum("request_kind", p.get("request_kind"), "假勤类型")
    date_from = p["date_from"]
    date_to = p.get("date_to") or date_from
    fields = {"EmployeeId": emp["id"], "Kind": 2, "DateFrom": date_from, "DateTo": date_to, "Reason": reason, "RequestKind": request_kind}

    if request_kind == 0:  # 请假必须说清假别，外出/出差没有假别这个概念
        fields["LeaveType"] = _enum("leave_type", p.get("leave_type"), "假别")

    has_time = p.get("start") is not None or p.get("end") is not None
    has_part = p.get("start_part") is not None or p.get("end_part") is not None
    if has_time and has_part:
        raise resolve.ResolveError("时刻和半天只能选一种，不要同时给 start/end 和 start_part/end_part")
    if not has_time and not has_part:
        raise resolve.ResolveError("要给开始和结束：按时刻给 start/end，或按半天给 start_part/end_part")
    if request_kind == 2 and has_time:
        raise resolve.ResolveError("出差只能按半天登记（start_part/end_part：上午/下午），不支持精确到时刻")
    if request_kind == 1 and has_part:
        raise resolve.ResolveError("外出只能按时刻登记（start/end），不支持按半天")

    if has_part:
        fields["Granularity"] = 1
        fields["StartPart"] = _enum("day_part", p.get("start_part"), "开始半天")
        fields["EndPart"] = _enum("day_part", p.get("end_part"), "结束半天")
    else:
        fields["Granularity"] = 0
        fields["StartLocal"] = f"{date_from}T{p['start']}:00"
        fields["EndLocal"] = f"{date_to}T{p['end']}:00"

    stated_duration = p.get("stated_duration")
    if stated_duration is not None:
        fields["StatedDuration"] = stated_duration
        fields["StatedUnit"] = _enum("duration_unit", p.get("stated_unit"), "时长单位")

    text, structured, preview = await _run_preview(api, token, emp, fields)
    if fields.get("StatedDuration") is None:
        # 这是后端按这个人的排班算出来的时长，不是代码里定的默认值；HR 没给就照它提交，给了以 HR 的为准
        fields["StatedDuration"] = preview["suggestedDuration"]
        fields["StatedUnit"] = preview["suggestedUnit"]
    unit_zh = label("duration_unit", preview["suggestedUnit"])
    text += f"\n按这个人的规则算出时长 {preview['suggestedDuration']} {unit_zh}（你没给时长就按这个提交，给了以你的为准）"

    if structured["changedCount"] == 0:
        return PreviewResult(text, structured, {"fields": fields}, block_reason="refused")
    return PreviewResult(text, structured, {"fields": fields})


async def preview_excuse_day(api, token, p, periods):
    emp = await resolve.employee(api, token, p["employee"])
    reason = _check_reason(p.get("reason"))
    names = p.get("excused_flags") or []
    if not names:
        raise resolve.ResolveError(f"至少选一项要豁免的判定：{_EXCUSE_HINT}")
    bits = 0
    for name in names:
        if name not in _EXCUSE_BITS:
            raise resolve.ResolveError(f"不认识的判定「{name}」，可选：{_EXCUSE_HINT}")
        bits |= _EXCUSE_BITS[name]
    d = p["date"]
    fields = {"EmployeeId": emp["id"], "Kind": 3, "DateFrom": d, "DateTo": d, "Reason": reason, "ExcusedFlags": bits}
    return await _finish(api, token, emp, fields)


def _md(d: str) -> str:
    parsed = _date.fromisoformat(d[:10])
    return f"{parsed.month}/{parsed.day}"


def _confirm_dates(raw, whole: str = "要确认整个周期剩下的异常日", some: str = "要确认指定的日子") -> list[str] | None:
    if raw is None:
        return None
    # 空列表不能等同于「整个周期」：模型传 [] 多半是想表达「没有要确认的日子」，照整月提交会确认一大批
    if not raw:
        raise resolve.ResolveError(f"dates 给了空列表；{whole}就不要给 dates，{some}就把日期列全（YYYY-MM-DD）")
    for d in raw:
        try:
            _date.fromisoformat(d)
        except (TypeError, ValueError):
            raise resolve.ResolveError(f"日期「{d}」格式不对，要 YYYY-MM-DD") from None
    return list(raw)


async def _confirm_scope(api, token, p, verb: str) -> tuple[dict, dict, str]:
    """确认与撤销确认共用的入参：谁、哪个周期、哪几天、理由。verb 只用在报错措辞里。"""
    emp = await resolve.employee(api, token, p["employee"])
    reason = _check_reason(p.get("reason"))
    dates = _confirm_dates(p.get("dates")) if verb == "确认" else _confirm_dates(p.get("dates"), "要撤销整个周期里全部生效中的确认", "要撤销指定日子的确认")
    period = (p.get("period") or "").strip()
    if not period:
        if not dates:
            raise resolve.ResolveError("要给 period（周期编码，如 2026-08）；只给了具体日期时可以不给 period，但至少要有一个日期")
        found = await api.period_for_date(token, dates[0])
        if found is None:
            raise resolve.ResolveError(f"{dates[0]} 这一天不在任何周期里，没法{verb}。")
        period = found["code"]
    body = {"employeeId": emp["id"], "periodCode": period, "reason": reason}
    if dates is not None:
        body["dates"] = dates
    return emp, body, period


async def preview_correction_confirm(api, token, p, periods):
    emp, body, period = await _confirm_scope(api, token, p, "确认")
    preview = await api.preview_confirm(token, body)
    confirmable = preview.get("confirmable") or []
    skipped = preview.get("skipped") or []
    skipped_text = "、".join(f"{_md(s['date'])} {label('confirm_skip_reason', s['reason'])}" for s in skipped)
    header = f"{emp['name']} / {_account(emp) or '无账号'}"
    structured = {"confirmable": confirmable, "skipped": skipped, "confirmableCount": len(confirmable), "skippedCount": len(skipped), "periodCode": period}

    if not confirmable:
        line = "没有可确认的日子" + (f"；跳过 {len(skipped)} 天：{skipped_text}" if skipped else "")
        return PreviewResult(f"{header}\n{line}", structured, {"body": body}, block_reason="refused",
                             refuse_basis="系统会拒绝：没有可确认的日子。", refuse_next="这些日子要么没有异常、要么已经处理过，不用再确认；换个日期或周期再预览。")

    def verdict(d: dict) -> str:
        text = d.get('verdict') or '、'.join(day_flags(d.get('issueFlags'))) or '异常'
        # 班次与打卡不符的天确认的是「排班是对的」，确认后改按排班计入判罚，列出的已是改后的数字
        return f"{text}（确认排班，改按排班计入）" if d.get("confirmsSchedule") else text
    verdicts = "、".join(f"{_md(d['date'])} {verdict(d)}" for d in confirmable)
    unchanged = "" if any(d.get("confirmsSchedule") for d in confirmable) else "，数字不变"
    line = f"确认 {len(confirmable)} 天无误{unchanged}：{verdicts}" + (f"；跳过 {len(skipped)} 天：{skipped_text}" if skipped else "")
    return PreviewResult(f"{header}\n{line}", structured, {"body": body})


async def execute_correction_confirm(api, token, payload):
    return await api.confirm(token, payload["body"])


UNKNOWN_CONFIRMER = "确认人不详"


def _confirmer(item: dict) -> str:
    return item.get("confirmedByName") or UNKNOWN_CONFIRMER


def _confirmer_note(item: dict) -> str:
    confirmed_on = local_date(item.get("confirmedAtUtc"))
    return f"{_confirmer(item)}，{confirmed_on[5:]} 确认" if confirmed_on else _confirmer(item)


def _confirmer_summary(revocable: list[dict]) -> str:
    """确认人不止一位时给一句汇总；撤销只能整批或按 dates 选，HR 得知道这批里混着别人的确认。"""
    counts: dict[str, int] = {}
    unknown = 0
    for item in revocable:
        if item.get("confirmedByName"):
            counts[item["confirmedByName"]] = counts.get(item["confirmedByName"], 0) + 1
        else:
            unknown += 1
    if len(counts) < 2 and not unknown:
        return ""
    parts = []
    if counts:
        parts.append(f"这批确认来自 {len(counts)} 人：" + "、".join(f"{name} {n} 天" for name, n in counts.items()))
    if unknown:
        parts.append(f"另有 {unknown} 天{UNKNOWN_CONFIRMER}")
    return "；".join(parts) + "；只撤其中几天，告诉我日期再预览"


# 确认班次不符的天时后端一并记了确认排班，整批撤销会连它一起撤并重算，这些天回到待处理
_REVOKE_NUMBERS = "其余数字不变；班次与打卡不符的天例外：一并撤回确认排班并自动重算，这些天回到待处理，不计出勤、工时、请假。"


async def preview_correction_confirm_revoke(api, token, p, periods):
    emp, body, period = await _confirm_scope(api, token, p, "撤销确认")
    preview = await api.preview_revoke_confirmations(token, body)
    revocable = preview.get("revocable") or []
    skipped = preview.get("skipped") or []
    skipped_text = "、".join(f"{_md(s['date'])} {label('revoke_confirm_skip_reason', s['reason'])}" for s in skipped)
    header = f"{emp['name']} / {_account(emp) or '无账号'}"
    structured = {"revocable": revocable, "skipped": skipped, "revocableCount": len(revocable), "skippedCount": len(skipped), "periodCode": period}
    tail = f"；跳过 {len(skipped)} 天：{skipped_text}" if skipped else ""

    if not revocable:
        return PreviewResult(f"{header}\n没有可撤销的确认{tail}", structured, {"body": body}, block_reason="refused",
                             refuse_basis="系统会拒绝：没有可撤销的确认。", refuse_next="这些日子没有生效中的确认，或不在周期内；换个日期或周期再预览。")

    verdicts = "、".join(f"{_md(d['date'])} {d.get('verdict') or '异常'}（{_confirmer_note(d)}）" for d in revocable)
    text = f"{header}\n撤销 {len(revocable)} 天的确认，这几天回到未复核：{verdicts}{tail}\n{_REVOKE_NUMBERS}"
    if summary := _confirmer_summary(revocable):
        text += f"\n{summary}"
    return PreviewResult(text, structured, {"body": body})


async def execute_correction_confirm_revoke(api, token, payload):
    return await api.revoke_confirmations(token, payload["body"])


def _is_active(item: dict) -> bool:
    status = item.get("status")
    return status == 0 or status == "Active"


def _in_range(item: dict, d: str) -> bool:
    return (item.get("dateFrom") or "")[:10] <= d <= (item.get("dateTo") or "")[:10]


async def preview_correction_revoke(api, token, p, periods):
    emp = await resolve.employee(api, token, p["employee"])
    reason = _check_reason(p.get("reason"))
    d = p["date"]
    kind_zh = p.get("kind")
    period = await api.period_for_date(token, d)
    if period is None:
        raise resolve.ResolveError(f"{d} 这一天不在任何周期里，查不到纠正记录。")
    body = await api.list_corrections_by_employee(token, emp["id"], period["dateFrom"][:10], period["dateTo"][:10])
    items = body.get("items") or []

    matches = [it for it in items if _is_active(it) and _in_range(it, d)]
    if kind_zh:
        matches = [it for it in matches if label("correction_kind", it.get("kind")) == kind_zh]

    if not matches:
        month_list = "、".join(f"{(it.get('dateFrom') or '')[5:10]} {label('correction_kind', it.get('kind'))}" for it in items) or "无"
        raise resolve.ResolveError(f"这天没有生效中的纠正；本周期的纠正：{month_list}")
    if len(matches) > 1:
        listing = "、".join(f"{label('correction_kind', it.get('kind'))}「{it.get('detail') or ''}」" for it in matches)
        raise resolve.ResolveError(f"「{d}」有 {len(matches)} 条生效中的纠正，我不替你挑：{listing}。说清种类（kind）能帮我缩小范围。")

    correction = matches[0]
    preview = await api.preview_correction_revoke(token, correction["id"])
    text, structured = render_correction_preview(preview, {"name": emp["name"], "account": _account(emp)})
    header, _, rest = text.partition("\n")
    revoke_line = f"作废「{correction.get('detail') or ''}」（{(correction.get('creationTime') or '')[:10]} 建）"
    payload = {"correctionId": correction["id"], "reason": reason}

    if structured["reviewOnly"]:
        # 撤销确认不改任何数字，只是让这天回到待复核；按「没有变化」拒绝会让 HR 永远撤不掉一次确认错了的复核
        return PreviewResult(f"{header}\n{revoke_line}\n数字不变，这天回到未复核", structured, payload)
    if structured["changedCount"] == 0:
        text = f"{header}\n{revoke_line}\n作废后没有任何一天会变，不用作废。"
        return PreviewResult(text, structured, payload, block_reason="refused")
    text = f"{header}\n{revoke_line}\n{rest}"
    return PreviewResult(text, structured, payload)


async def execute_correction_revoke(api, token, payload):
    return await api.revoke_correction(token, payload["correctionId"], {"reason": payload["reason"]})


register(ChangeKind("correction_add_punch", PERMISSION, preview_add_punch, execute_correction,
                    "employee, date, time, punch_kind?（上下班卡/外出卡，默认上下班卡——卡的种类，不是判罚参数）, reason"))
register(ChangeKind("correction_void_punch", PERMISSION, preview_void_punch, execute_correction,
                    "employee, date, time, reason"))
register(ChangeKind("correction_add_request", PERMISSION, preview_add_request, execute_correction,
                    "employee, request_kind（请假/外出/出差）, leave_type?（请假必填）, date_from, date_to?（默认=date_from）, "
                    "start?/end?（HH:MM，按时刻）或 start_part?/end_part?（上午/下午，按半天）, stated_duration?, stated_unit?（小时/天）, reason"))
register(ChangeKind("correction_excuse_day", PERMISSION, preview_excuse_day, execute_correction,
                    "employee, date, excused_flags[]（迟到/早退/缺上班卡/缺下班卡/旷工，至少一项）, reason"))
register(ChangeKind("correction_confirm", PERMISSION, preview_correction_confirm, execute_correction_confirm,
                    "employee, period（周期编码，如 2026-08；只给 dates 时可省，取第一个日期所在周期）, dates?[]（YYYY-MM-DD；不给=该周期剩下的全部未复核异常日）, reason。"
                    "用于 HR 看过某些异常日、认定判定无误、不改任何数字，只让它们不再出现在待复核里；判定对不上要改数字用补打卡/补假勤单/豁免，不要用这个"))
register(ChangeKind("correction_revoke", REVOKE_PERMISSION, preview_correction_revoke, execute_correction_revoke,
                    "employee, date, kind?（补打卡/作废打卡/补假勤单/豁免当天判定/确认无误/确认排班，用来在同一天多条纠正里挑一条；撤销确认无误数字不变，这天回到未复核）, reason"))
register(ChangeKind("correction_confirm_revoke", REVOKE_PERMISSION, preview_correction_confirm_revoke, execute_correction_confirm_revoke,
                    "employee, period（只给 dates 时可省，取第一个日期所在周期）, dates?[]（YYYY-MM-DD；不给=该周期内全部生效中的确认）, reason。"
                    "整月确认错了一次撤回；撤销不改数字、不重算，只有班次与打卡不符的天例外（一并撤回确认排班并重算，回到待处理、不计出勤）；单天撤用 correction_revoke"))
