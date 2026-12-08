from dataclasses import dataclass, field
from datetime import date, datetime, timezone

from .backend import BackendError, HrcApi
from .days import TENANT_TZ
from .labels import label


@dataclass
class Period:
    code: str
    date_from: date
    date_to: date
    closed: bool
    summarized_at: datetime | None
    summarized_employees: int


@dataclass
class MonthImpact:
    code: str
    employees: int
    days: int


@dataclass
class AffectedMonths:
    open: list[MonthImpact] = field(default_factory=list)
    closed: list[str] = field(default_factory=list)


def _utc(value: str | None) -> datetime | None:
    if not value:
        return None
    dt = datetime.fromisoformat(value.replace("Z", "+00:00"))
    return dt if dt.tzinfo else dt.replace(tzinfo=timezone.utc)


def parse_periods(items: list[dict]) -> list[Period]:
    out = []
    for it in items:
        out.append(Period(
            code=it["code"], date_from=date.fromisoformat(it["dateFrom"][:10]), date_to=date.fromisoformat(it["dateTo"][:10]),
            closed=it.get("status") in (1, "Closed"),
            summarized_at=_utc(it.get("summarizedAtUtc")), summarized_employees=int(it.get("summarizedEmployees") or 0)))
    return sorted(out, key=lambda p: p.date_from)


def affected_months(spans: list[tuple[str, date, date | None]], periods: list[Period]) -> AffectedMonths:
    """改动区间 ∩ 各周期：未封账的按月算人与天，已封账的只列出来——那些月份一天都不会变。"""
    out = AffectedMonths()
    horizon = max((p.date_to for p in periods if not p.closed), default=None)
    for p in periods:
        people, days = set(), 0
        for emp, start, end in spans:
            end = end or horizon or p.date_to
            lo, hi = max(start, p.date_from), min(end, p.date_to)
            if lo <= hi:
                people.add(emp); days += (hi - lo).days + 1
        if not people:
            continue
        (out.closed.append(p.code) if p.closed else out.open.append(MonthImpact(p.code, len(people), days)))
    return out


def months_in_range(from_: date, to: date | None, periods: list[Period]) -> AffectedMonths:
    out = AffectedMonths()
    for p in periods:
        if p.date_to < from_ or (to is not None and p.date_from > to):
            continue
        (out.closed.append(p.code) if p.closed else out.open.append(MonthImpact(p.code, 0, 0)))
    return out


def local_time(utc: str | None) -> str:
    """后端的 *Utc 字段转租户本地时间，格式 MM-DD HH:MM；空值返回空串。"""
    dt = _utc(utc)
    return dt.astimezone(TENANT_TZ).strftime("%m-%d %H:%M") if dt else ""


def local_date(utc: str | None) -> str:
    """后端的 *Utc 字段转租户本地日期，格式 YYYY-MM-DD；空值返回空串。"""
    dt = _utc(utc)
    return dt.astimezone(TENANT_TZ).strftime("%Y-%m-%d") if dt else ""


NOT_SUMMARIZED = "重算过但月报还没汇总"


def _period_ended(wb: dict, today: date | None) -> bool:
    try:
        end = date.fromisoformat(str(wb.get("dateTo"))[:10])
    except ValueError:
        return False
    return (today or datetime.now(TENANT_TZ).date()) > end


def _period_started(wb: dict, today: date | None) -> bool:
    try:
        start = date.fromisoformat(str(wb.get("dateFrom"))[:10])
    except ValueError:
        return True
    return (today or datetime.now(TENANT_TZ).date()) >= start


PUNCH_NOT_IMPORTED = "这个周期的打卡还没导，数字不能用"
PUNCH_PARTIAL_PREFIX = "打卡只导到"


def punch_coverage(wb: dict) -> dict | None:
    """工作台齐备度里「打卡」那一项；后端没回这项时返回 None（不据此下结论）。"""
    for c in wb.get("importCoverage") or []:
        if label("import_kind", c.get("kind")) == "打卡":
            return c
    return None


def punch_progress_note(wb: dict, today: date | None = None) -> str | None:
    """周期进行中、打卡已导到某天：数字不算过时，但要如实说只算到哪天。"""
    c = punch_coverage(wb)
    through = str((c or {}).get("coveredThrough") or "")[:10]
    if not c or not c.get("lastBatchId") or not through or _period_ended(wb, today) or not _period_started(wb, today):
        return None
    return f"数字只算到 {through} 的打卡"


def _punch_reason(wb: dict, today: date | None) -> str | None:
    c = punch_coverage(wb)
    # 还没开始的周期本来就没有打卡可导，说「没导」会把 HR 引去导一份不存在的数据
    if c is None or not _period_started(wb, today):
        return None
    if not c.get("lastBatchId"):
        return PUNCH_NOT_IMPORTED
    through = str(c.get("coveredThrough") or "")[:10]
    if _period_ended(wb, today) and through and through < str(wb.get("dateTo"))[:10]:
        return f"{PUNCH_PARTIAL_PREFIX} {through}"
    return None


def stale_reasons(wb: dict, today: date | None = None) -> list[str]:
    """today 可注入便于测试；默认取租户今天。"""
    reasons = []
    punch = _punch_reason(wb, today)
    if punch:
        reasons.append(punch)
    if wb.get("configChangedSinceLastRun"):
        reasons.append(f"配置在上次重算之后改过（{local_time(wb.get('configChangedAtUtc'))}）")
    if wb.get("importedSinceLastRun"):
        reasons.append("上次重算之后又导入过数据")
    if wb.get("lastRunId") and _utc(wb.get("summarizedAtUtc")) is None:
        reasons.append(NOT_SUMMARIZED)
    # 后端的未核算天数不排除未来日子，周期没结束时这个数字天然大于零，不是过时
    if wb.get("uncalculatedDays") and _period_ended(wb, today):
        reasons.append(f"还有 {wb['uncalculatedDays']} 个排班日没核算")
    return reasons


def stale_action(reasons: list[str]) -> str:
    if PUNCH_NOT_IMPORTED in reasons:
        return "先用 hrc_bulk_import 导入这个周期的打卡，导完再重算。"
    if any(r.startswith(PUNCH_PARTIAL_PREFIX) for r in reasons):
        return "先补导缺的打卡（hrc_bulk_import），导完再重算这个月。"
    if all(r == NOT_SUMMARIZED for r in reasons):
        return "月报汇总还没完成，稍后再看或汇总一次。"
    return "要新数字先重算这个月。"


# 这些导入种类已停用，用户不再能上传——如果没有历史批次，就不在齐备度里列出
_RETIRED_IMPORT_KINDS = {"企微花名册", "离职记录", "企微标签"}
_NEVER_IMPORTED = "没导过"
_PARTIAL = "没覆盖整个周期"


def import_coverage(wb: dict) -> list[dict]:
    """每种导入的数据齐备度，与工作台「本周期数据齐备度」卡同一套说法；每行 kind、coverage、hints。"""
    rows = []
    for c in wb.get("importCoverage") or []:
        kind = label("import_kind", c.get("kind"))
        if kind in _RETIRED_IMPORT_KINDS and not c.get("lastBatchId"):
            continue
        if not c.get("lastBatchId"):
            text = _NEVER_IMPORTED
        elif c.get("coveredFrom") or c.get("coveredThrough"):
            text = f"{c.get('coveredFrom') or '—'}～{c.get('coveredThrough') or '—'}"
            if (c.get("coveredFrom") or "") > (wb.get("dateFrom") or "") or (c.get("coveredThrough") or "") < (wb.get("dateTo") or ""):
                text += f"，{_PARTIAL}"
        else:
            text = "已导入"
        hints = []
        if c.get("skippedNotInRoster"):
            hints.append(f"{c['skippedNotInRoster']} 行因账号未关联员工被跳过，查本月 HR 花名册或待绑定账号")
        rows.append({"kind": kind, "coverage": text, "hints": hints})
    return rows


def data_completeness(wb: dict, today: date | None = None) -> dict:
    """周期视图里的数据齐备度：stale 与 hrc_get_period_status 同义，已封账的数字不再变化、不算过时。
    started / inProgress 决定哪些覆盖情况算提示：周期进行中数据本来就只到今天，还没开始的周期本来就没有可导的数据。"""
    reasons = stale_reasons(wb, today)
    started = _period_started(wb, today)
    in_progress = started and not _period_ended(wb, today)
    return {"stale": bool(reasons) and wb.get("status") not in (1, "Closed"), "staleReasons": reasons, "importCoverage": import_coverage(wb),
            "started": started, "inProgress": in_progress}


def _gap(row: dict, dc: dict) -> str | None:
    """覆盖情况本身算不算提示：没导过、或周期已结束仍没覆盖整个周期。"""
    if row["coverage"] == _NEVER_IMPORTED:
        return _NEVER_IMPORTED
    if row["coverage"].endswith(_PARTIAL) and not dc["inProgress"]:
        return _PARTIAL
    return None


def _coverage_text(row: dict, dc: dict) -> str:
    # 进行中的周期没覆盖到月底是常态，只为别的提示列出这一行时不说「没覆盖整个周期」
    return row["coverage"] if _gap(row, dc) else row["coverage"].removesuffix(f"，{_PARTIAL}")


def completeness_text(dc: dict | None) -> str | None:
    """取证工具依据里的一句：只列过时原因与有提示的导入种类；都没有、或周期还没开始时返回 None。"""
    if dc is None:
        return "数据齐备度没取到"
    if not dc["started"]:
        return None
    parts = (["数字可能已过时（" + "；".join(dc["staleReasons"]) + "）"] if dc["stale"] else []) + [
        "，".join([f"{c['kind']} {_coverage_text(c, dc)}", *c["hints"]]) for c in dc["importCoverage"] if c["hints"] or _gap(c, dc)]
    return "数据齐备度：" + "；".join(parts) if parts else None


def import_hints(dc: dict) -> list[str]:
    """有提示的导入种类各写成一短句（如「请假没导过」「打卡 3 行因账号未关联员工被跳过」）；周期还没开始时为空。"""
    if not dc["started"]:
        return []
    out = []
    for c in dc["importCoverage"]:
        if gap := _gap(c, dc):
            out.append(f"{c['kind']}{gap}")
        # 跳过行数那条后半句是去哪查，这里只留前半句
        out += [f"{c['kind']} {h.split('，')[0]}" for h in c["hints"]]
    return out


async def stale_note(api: HrcApi, token: str, code: str) -> str | None:
    """未封账且周期有过时原因时给一句提示；读不到周期（含无权限）一律不提示，不拖累结果工具。"""
    try:
        wb = await api.get_period(token, code)
    except BackendError:
        return None
    if wb.get("status") in (1, "Closed"):
        return None
    return stale_note_text(code, stale_reasons(wb))


def stale_note_text(code: str, reasons: list[str]) -> str | None:
    """未封账周期的过时提示；没有原因时返回 None。已封账的由调用方先排除。"""
    if not reasons:
        return None
    return f"**{code} 的数字可能已过时**：" + "；".join(reasons) + "。" + stale_action(reasons)
