import httpx

from ..backend import BackendError, Unauthorized
from ..labels import label, parse_label
from ..tools.day_roster import punched_by_group
from . import ChangeKind, PreviewResult, register, resolve
from .render import render_config_impact

# 每天要逐组取排班与核算结果，上限只为控制一次预览的后端调用量
REST_DAY_PUNCH_DATES = 5
# 补休在排班里生成补休日，同样不上班
_REST_TYPES = ("法定节假日", "公司假日", "补休")
_WORKDAY_TYPE = "调休上班"


async def _find_calendar(api, token, key: str, year: int) -> dict:
    """先按编码精确找，找不到再按名称精确找；名称重名不替 HR 挑。"""
    calendars = await api.list_calendars(token, year=year)
    by_code = [c for c in calendars if c.get("code") == key]
    hits = by_code or [c for c in calendars if c.get("name") == key]
    if len(hits) == 1:
        return hits[0]
    if hits:
        kind = "编码" if by_code else "名称"
        raise resolve.ResolveError(f"{year} 年{kind}为「{key}」的日历有 {len(hits)} 本：" +
                                   "、".join(f"编码 {h.get('code')}" for h in hits) + "，请用编码")
    listed = "、".join(f"{c.get('name')}（{c.get('code')}）" for c in calendars) or "（一本也没有）"
    raise resolve.ResolveError(f"没有 {year} 年名称或编码为「{key}」的日历；这一年有：{listed}")


def _is_rest(entry_type) -> bool:
    return label("holiday_entry_type", entry_type) in _REST_TYPES


async def rest_day_punches(days: list[tuple[str, str]], fetch, describe) -> tuple[list[str], dict]:
    """改成休息的日子逐天列当天打卡，最多 REST_DAY_PUNCH_DATES 天：days 是 (日期, 这一行的开头)，
    fetch(日期) 给 {count, ...}，这天还没核算时给 None；describe(开头, 结果) 写取到结果时的那一行。"""
    rows, lines = [], []
    for d, prefix in days[:REST_DAY_PUNCH_DATES]:
        try:
            punched = await fetch(d)
        except Unauthorized:
            raise
        except (BackendError, httpx.HTTPError):
            rows.append({"date": d, "count": None, "reason": "unavailable"})
            lines.append(f"{prefix}当天打卡人数没取到")
            continue
        if punched is None:
            rows.append({"date": d, "count": None, "reason": "notCalculated"})
            lines.append(f"{prefix}当天还没有核算结果")
            continue
        rows.append({"date": d, **punched})
        lines.append(describe(prefix, punched))
    rest = [d for d, _ in days[REST_DAY_PUNCH_DATES:]]
    structured = {"punchedOnRestDays": rows}
    if rest:
        structured["restDaysNotListed"] = rest
        lines.append(f"另有 {len(rest)} 天改成休息没有逐天列打卡人数（{'、'.join(d[5:10] for d in rest)}），要看哪天用 hrc_get_day_roster 查")
    return lines, structured


def _calendar_punch_line(prefix: str, punched: dict) -> str:
    """变成休息（或删掉调休上班后可能休息）的日子当天谁来打过卡：这些卡改完会变成休息日打卡；已是例外排班的人日历改不动。"""
    count, pinned = punched["count"], punched["pinned"]
    if not count and not pinned:
        return f"{prefix}当天没有人打卡"
    groups = "、".join(f"{g['group']} {g['count']} 人" for g in punched["byGroup"])
    ask = "要不要先给这些人登记例外排班上班、用什么班次由 HR 定，不登记的话这些卡会变成休息日打卡"
    if not pinned:
        return f"{prefix}当天有打卡 {count} 人（{groups}）；{ask}"
    line = f"{prefix}当天有打卡 {count + pinned} 人，其中 {pinned} 人已有例外排班，不受这次改动影响"
    return line + (f"；其余 {count} 人（{groups}），{ask}" if count else "")


async def _rest_day_punches(api, token, days: list[tuple[str, bool]]) -> tuple[list[str], dict]:
    marked = [(d, f"{d[5:10]} 删掉调休上班后（按考勤组作息可能是休息）：" if removed else f"{d[5:10]} 改成休息后：") for d, removed in days]
    return await rest_day_punches(marked, lambda d: punched_by_group(api, token, d), _calendar_punch_line)


async def preview_calendar_create(api, token, p, periods):
    body = {"code": p["code"], "year": int(p["year"]), "name": p["name"], "isActive": True}
    text = ("影响面为空：新日历还没有任何考勤组用它，也还没有条目。\n"
            f"编码 {body['code']}\n年份 {body['year']}\n名称 {body['name']}")
    return PreviewResult(text, {"body": body, "needsRecalculation": False, "emptyImpact": True}, {"body": body})


async def execute_calendar_create(api, token, payload):
    return await api.create_calendar(token, payload["body"])


async def preview_calendar_entries_update(api, token, p, periods):
    set_items = p.get("set") or []
    remove_dates = p.get("remove_dates") or []
    if not set_items and not remove_dates:
        raise resolve.ResolveError("set 和 remove_dates 至少要给一个，不然没有要改的条目")

    calendar = await _find_calendar(api, token, p["calendar"], int(p["year"]))
    entries: dict[str, dict] = {e["date"]: dict(e) for e in calendar.get("entries") or []}

    added = changed = removed = 0
    lines: list[str] = []
    rest_days: dict[str, bool] = {}

    for item in set_items:
        d = item["date"]
        new_type = parse_label("holiday_entry_type", item["type"])
        old = entries.get(d)
        description = item["description"] if "description" in item else (old.get("description") if old else None)
        if old is None:
            added += 1
            lines.append(f"{d[5:10]} {label('holiday_entry_type', new_type)}（新增）")
        elif old.get("type") != new_type:
            changed += 1
            lines.append(f"{d[5:10]} {label('holiday_entry_type', new_type)}（原 {label('holiday_entry_type', old.get('type'))}）")
        if _is_rest(new_type) and (old is None or not _is_rest(old.get("type"))):
            rest_days[d] = False
        entries[d] = {"date": d, "type": new_type, "description": description, "source": 0}

    for d in remove_dates:
        old = entries.get(d)
        if old is None:
            raise resolve.ResolveError(f"{d} 在这本日历里没有条目")
        if old.get("source") in (1, "Statutory"):
            return PreviewResult("法定节假日条目来自官方数据源，不在这里删；要调整请用「调休上班」或「补休」覆盖那一天。", {}, {}, block_reason="refused")
        removed += 1
        lines.append(f"{d[5:10]} 删除（原 {label('holiday_entry_type', old.get('type'))}）")
        if label("holiday_entry_type", old.get("type")) == _WORKDAY_TYPE:
            rest_days[d] = True
        del entries[d]

    body = {
        "entries": [entries[d] for d in sorted(entries)],
        "exclusions": calendar.get("exclusions") or [],
        "recalculateAfterSave": False,
    }
    impact = await api.preview_calendar_entries(token, calendar["id"], body)
    impact_text, impact_structured = render_config_impact(impact, periods, f"日历「{calendar['name']}」")
    punch_lines, punch_structured = await _rest_day_punches(api, token, sorted(rest_days.items()))
    header = f"条目变化：新增 {added}、改类型 {changed}、删除 {removed}"
    text = "\n".join([header, *lines, *punch_lines, impact_text])
    structured = {"added": added, "changed": changed, "removed": removed, **punch_structured, **impact_structured}
    return PreviewResult(text, structured, {"calendarId": calendar["id"], "body": body})


async def execute_calendar_entries_update(api, token, payload):
    return await api.replace_calendar_entries(token, payload["calendarId"], payload["body"])


register(ChangeKind("holiday_calendar_create", "Attendance.HolidayCalendars.Create", preview_calendar_create, execute_calendar_create,
                    "code, year, name"))
register(ChangeKind("holiday_calendar_entries_update", "Attendance.HolidayCalendars.Update", preview_calendar_entries_update, execute_calendar_entries_update,
                    "calendar（日历名称或编码）, year, set?（[{date, type（法定节假日/公司假日/调休上班/补休）, description?}]，按日期覆盖或新增）, "
                    "remove_dates?（[YYYY-MM-DD]，法定来源的条目不能删，请改用 set 覆盖成调休上班/补休）"))
