from ...backend import BackendError, HrcApi, Unauthorized
from ...text import four_parts
from .. import ToolOutcome
from . import common

NOUN = "节假日日历"


async def _groups(api: HrcApi, token: str) -> list[dict] | None:
    """考勤组读不到时说不出谁在用日历，但日历本身照样能读；返回 None 由调用方如实说。"""
    try:
        return await api.list_groups(token)
    except Unauthorized:
        raise
    except BackendError:
        return None


def _row(code: str, cals: list[dict], groups: list[dict] | None, next_year: int) -> dict:
    cals = sorted(cals, key=lambda c: c.get("year") or 0)
    active_years = [c["year"] for c in cals if c.get("isActive")]
    users = [{"name": g.get("name"), "active": bool(g.get("isActive"))} for g in groups or [] if g.get("holidayCalendarCode") == code]
    return {"code": code, "name": cals[-1].get("name"),
            "years": [{"year": c.get("year"), "name": c.get("name"), "entries": len(c.get("entries") or []), "active": bool(c.get("isActive")), "default": bool(c.get("isDefault"))}
                      for c in cals],
            "latestYear": max(active_years, default=None), "missingNextYear": bool(active_years) and max(active_years) < next_year,
            "groups": users}


def _stopped(g: dict) -> str | None:
    name = g.get("name")
    return f"{name}（已停用）" if name is not None and not g.get("isActive") else name


def _year_text(y: dict) -> str:
    return f"{y['year']} 年 {y['entries']} 条" + "".join(m for m, on in (("，当年默认日历", y["default"]), ("，已停用", not y["active"])) if on)


def _line(r: dict, grouped: bool) -> str:
    users = "、".join(g["name"] + ("（已停用）" if not g["active"] else "") for g in r["groups"])
    return (f"{r['name']}（编码 {r['code']}）：{'；'.join(_year_text(y) for y in r['years'])}"
            + (f"；使用它的考勤组：{users}" if users else "；没有考勤组选它" if grouped else ""))


async def read(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    next_year = int(common.today()[:4]) + 1
    by_code: dict[str, list[dict]] = {}
    for c in await api.list_calendars(token):
        by_code.setdefault(c.get("code"), []).append(c)
    groups = await _groups(api, token)
    rows = [_row(code, cals, groups, next_year) for code, cals in sorted(by_code.items(), key=lambda kv: str(kv[0]))]
    on_default = [_stopped(g) for g in groups or [] if not g.get("holidayCalendarCode")]
    if not rows:
        return ToolOutcome(four_parts("节假日日历", "没有节假日日历。", "一本都没建。", "到【配置】→【节假日日历】建年度日历；怎么配用 hrc_how_to 查节假日日历。"),
                           {"what": "calendars", "items": [], "outcome": "none", "nextYear": next_year, "groupsOnDefault": on_default})
    missing = [r for r in rows if r["missingNextYear"]]
    # 一个启用年度都没有的编码已经整本不用了，不提醒它明年
    warn = "".join(f"日历「{r['name']}」（{r['code']}）最晚只建到 {r['latestYear']} 年，明年（{next_year}）的日历还没建。" for r in missing)
    conclusion = f"共 {len(rows)} 个日历编码（按编码合并，每年一本）。" + warn
    basis = "\n".join(f"  - {_line(r, groups is not None)}" for r in rows)
    if groups is None:
        basis += "\n没有读到考勤组，说不出哪些考勤组在用它们。"
    elif on_default:
        basis += f"\n没选日历的考勤组按每年的默认日历排：{'、'.join(on_default)}。"
    basis += "\n条目不逐日列，这里只给每年的条目数。"
    return ToolOutcome(four_parts("节假日日历", conclusion, basis, "要看某年某天是不是假日，用 hrc_how_to 查节假日日历页；新建年度日历、改条目用 hrc_preview_change。"),
                       {"what": "calendars", "outcome": "ok", "nextYear": next_year, "items": rows, "groupsOnDefault": on_default})
