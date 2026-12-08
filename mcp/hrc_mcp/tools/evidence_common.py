"""两个取证工具共用的取数与说法：同一件事没取到、没有、不适用时，两边说得一样。"""
import asyncio
import re
from datetime import date, timedelta

import httpx

from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..days import TENANT_TZ, _parse_utc
from ..labels import label
from ..periods import parse_periods

# 技术常量：一次取回的未绑定账号与导入批次条数
UNBOUND_LIMIT = 1000
BATCH_LIMIT = 1000
# 技术常量：往前一个周期取最后打卡时每次带的员工数，人多时查询串过长会被拒
LOOKBACK_BATCH = 100
# 技术常量：文字里每条已知差异列企微说法的第一句，第一句超过这么多个字才截断；全文在结构化 related 里
CLAIM_CHARS = 120

WORKDAY = (0, "ScheduledWorkday")
# 名单也没取到时照实说，不写「无企微账号」让人当成一个账号
NO_NAME = "姓名没取到"
_ROSTER_KINDS = ("企微花名册", "HR 花名册")
# 会覆盖或改变异常日的单据：中文名与后端路径
REQUEST_KINDS = (("请假", "leave"), ("外出", "outing"), ("出差", "business-trip"), ("补卡", "makeup"))


def who(name: str | None, account: str | None) -> str:
    """给 HR 的文字里的人：「姓名（账号）」；哈希或手机号形式的账号 HR 认不出，所以有姓名就带上。"""
    if name and account:
        return f"{name}（{account}）"
    return account or name or NO_NAME


def _minutes_text(minutes: int) -> str:
    hours, rest = divmod(minutes, 60)
    if not hours:
        return f"{rest} 分"
    return f"{hours} 小时" + (f" {rest} 分" if rest else "")


def _round(minutes: float) -> int:
    return int(minutes + 0.5) if minutes >= 0 else -int(-minutes + 0.5)


def _span_text(a: int, b: int) -> str:
    """两个分钟数（a ≤ b）的区间：都不到 1 小时合写成「9–18 分」，否则各自带单位。"""
    return f"{a}–{b} 分" if b < 60 else f"{_minutes_text(a)}–{_minutes_text(b)}"


def offset_range_text(q: dict, early: str = "早到", late: str = "晚到", unit: str = "天") -> str:
    """偏移（负为提前、正为推后）分布的白话：给中间一半的两端，不给单个「一般」值——分布偏成两群时单个值哪一群都不像。
    q 是 quartiles 的结果；样本只有 1 个时照实说那一个；两端按分钟取整后相同就说一个数。unit 是样本的单位（一人的天、一组的人天）。"""
    n, lo, hi = q["n"], _round(q["q1"]), _round(q["q3"])
    if n == 1:
        m = _round(q["median"])
        return f"只有 1 {unit}：" + ("准点" if not m else f"{early if m < 0 else late} {_minutes_text(abs(m))}")
    head = f"{n} {unit}里有一半"
    if lo == hi:
        return head + ("准点" if not lo else f"{early if lo < 0 else late} {_minutes_text(abs(lo))}左右")
    if lo >= 0:
        return head + (f"在准点到{late} {_minutes_text(hi)}之间" if lo == 0 else f"{late} {_span_text(lo, hi)}")
    if hi <= 0:
        return head + (f"在{early} {_minutes_text(-lo)}到准点之间" if hi == 0 else f"{early} {_span_text(-hi, -lo)}")
    return head + f"在{early} {_minutes_text(-lo)}到{late} {_minutes_text(hi)}之间"


def clock_range_text(c: dict, unit: str = "天") -> str:
    """一天内时刻（首卡、末卡）分布的白话：中间一半的两端，c 的 q1、q3、median 是 HH:MM 或「次日 HH:MM」。"""
    if c["n"] == 1:
        return f"只有 1 {unit}：{c['median']}"
    head = f"{c['n']} {unit}里有一半在 "
    if c["q1"] == c["q3"]:
        return head + f"{c['q1']} 左右"
    # 两端都在次日时「次日」只写一次
    next_day = "次日 "
    if c["q1"].startswith(next_day) and c["q3"].startswith(next_day):
        return head + f"{next_day}{c['q1'].removeprefix(next_day)}–{c['q3'].removeprefix(next_day)} 之间"
    return head + f"{c['q1']}–{c['q3']} 之间"


def ratio_text(ratio: float) -> str:
    """相对本周期一般水平的倍数：2 倍以上取整，不到 2 倍保留一位小数。"""
    return f"是本周期一般水平的约 {round(ratio, 1):g} 倍" if ratio < 2 else f"是本周期一般水平的约 {round(ratio)} 倍"


def _reason(err: Exception, noun: str) -> str:
    if isinstance(err, Forbidden):
        return f"没有查看{noun}的权限"
    return err.message if isinstance(err, BackendError) else "暂时连不上后端"


async def attempt(coro, noun: str):
    """单块取数失败只影响那一块；令牌失效交给 server 统一处理。返回 (结果, 原因)。"""
    try:
        return await coro, None
    except Unauthorized:
        raise
    except (BackendError, httpx.HTTPError) as err:
        return None, _reason(err, noun)


async def all_requests(api: HrcApi, token: str, kinds, from_: str, to: str, status: int) -> list[tuple[str, dict]]:
    """几类单据要么全取到要么算没取到：少一类会把交集或覆盖说少。"""
    results = await asyncio.gather(*(api.list_requests(token, kind, None, from_, to, status=status) for _, kind in kinds))
    return [(zh, req) for (zh, _), rows in zip(kinds, results) for req in rows]


async def nothing():
    return None, None


async def previous_last_punch(api: HrcApi, token: str, date_from: str, ids: list[str]) -> tuple[dict[str, str], str]:
    """周期内没打卡的人往前一个周期再取一次最后打卡日。返回 ({员工: 日期}, 前一周期的取数状态)。"""
    periods = parse_periods(await api.list_periods(token))
    before = date.fromisoformat(date_from) - timedelta(days=1)
    prev = next((p for p in periods if p.date_to == before), None)
    if prev is None:
        return {}, "no_previous"
    chunks = [ids[i:i + LOOKBACK_BATCH] for i in range(0, len(ids), LOOKBACK_BATCH)]
    pages = await asyncio.gather(*(api.day_facts(token, prev.code, employee_ids=chunk) for chunk in chunks))
    last: dict[str, str] = {}
    for r in (row for page in pages for row in page):
        day = str(r.get("date") or "")[:10]
        if (r.get("punchCount") or 0) > 0 and day > last.get(r.get("employeeId"), ""):
            last[r.get("employeeId")] = day
    return last, "previous"


def last_punch(in_period: str | None, employee_id: str, lookback: tuple | None, lookback_err: str | None) -> tuple[str | None, str]:
    """最后打卡日及来源：period / previous / no_previous（没有前一周期）/ none / unavailable（往前取失败）。"""
    if in_period:
        return in_period, "period"
    if lookback_err:
        return None, "unavailable"
    previous, state = lookback or ({}, None)
    if employee_id in previous:
        return previous[employee_id], "previous"
    return None, "no_previous" if state == "no_previous" else "none"


def last_punch_text(last: str | None, source: str) -> str:
    if source == "unavailable":
        return "最后打卡没取到"
    if last:
        return f"最后打卡 {last}" + ("（前一周期）" if source == "previous" else "")
    return "周期内没有打卡，也没有前一周期" if source == "no_previous" else "本周期与前一周期都没有打卡"


def roster_import(batches: list[dict]) -> dict | None:
    rosters = [b for b in batches if label("import_kind", b.get("kind")) in _ROSTER_KINDS and b.get("creationTime")]
    if not rosters:
        return None
    latest = max(rosters, key=lambda b: _parse_utc(b["creationTime"]))
    return {"date": _parse_utc(latest["creationTime"]).astimezone(TENANT_TZ).date().isoformat(), "kind": label("import_kind", latest.get("kind"))}


def in_latest_roster(emp: dict | None, roster: dict | None) -> bool | None:
    """花名册导入那天在不在职。花名册即完整名单、不在册即离职，所以那天在职就是在那份花名册里。
    看全部任职段而不是与周期重叠的那些：花名册可能在周期之后才导入。没有花名册日期或不知道任职段时为 None。"""
    if emp is None or roster is None:
        return None
    day = roster["date"]
    return any((not (hire := str(s.get("hireDate") or "")[:10]) or hire <= day) and (not (leave := str(s.get("leaveDate") or "")[:10]) or leave >= day)
               for s in emp.get("employments") or [])


def roster_text(inside: bool | None, roster: dict | None, fetched: bool) -> str:
    if inside is not None:
        return f"在最近一次花名册里（{roster['date']}）" if inside else "不在最近一次花名册里"
    return "没有导入过花名册" if fetched and roster is None else "花名册情况没取到"


def same_name_unbound(name: str | None, unbound: dict) -> list[str]:
    return [u.get("account") for u in unbound.get("items") or [] if name and name in (u.get("seenNames") or [])]


def employment_spans(emp: dict | None, date_from: str, date_to: str) -> list[dict] | None:
    """与周期重叠的任职段。入职日为空即从一开始就在职，离职日为空即这一段没登记离职。
    员工名单里没有这个人时为 None：不知道此人的任职段，不能当成没有任职段。"""
    if emp is None:
        return None
    spans = []
    for s in emp.get("employments") or []:
        hire, leave = str(s.get("hireDate") or "")[:10] or None, str(s.get("leaveDate") or "")[:10] or None
        if (hire is None or hire <= date_to) and (leave is None or leave >= date_from):
            spans.append({"hireDate": hire, "leaveDate": leave})
    return spans


def employment_text(spans: list[dict] | None) -> str:
    if spans is None:
        return "任职记录没取到"
    if not spans:
        return "周期内没有登记的任职段"

    def one(s: dict) -> str:
        leave = f"离职日期 {s['leaveDate']}" if s["leaveDate"] else "在职，未登记离职日期"
        return f"入职日期 {s['hireDate']}，{leave}" if s["hireDate"] else leave
    return "；".join(map(one, spans))


def first_sentence(claim: str) -> str:
    """企微说法的第一句：只按句号切、不按分号切——例外限定（哪几个组照常上班）常在分号后面；单句仍太长时才截断并标省略。"""
    first = claim.split("。", 1)[0].strip() or claim
    return first[:CLAIM_CHARS] + "…" if len(first) > CLAIM_CHARS else first


def related_text(entry: dict) -> str:
    """文字里的一条已知差异：状态与企微说法的第一句。编号只放在结构化数据里，给 HR 的文字不出现条目编号。"""
    return f"{entry['status']} · 企微：{first_sentence(entry['claim'])}"


def group_text(group_id: str | None, names: dict | None) -> str:
    """文字里的组名：没有组写「无考勤组」；名单没取到或名单里查不到，写「组名没取到」，不编一个名字。"""
    if group_id is None:
        return "无考勤组"
    return (names or {}).get(group_id) or "组名没取到"


def _shift_day(day: str, n: int) -> str:
    return (date.fromisoformat(day) + timedelta(days=n)).isoformat()


def boundary_sides(spans: list[dict], date_from: str, until: str | None, punch_dates: set[str], issue_dates: set[str],
                   covered_dates: set[str], outside_dates: set[str] | None = None) -> list[dict]:
    """登记的入职日、离职日落在已核算范围内时，与任职段内的首次、最后打卡日对比。
    入职一侧的空档是入职日到首次打卡的前一天，离职一侧是最后打卡的次日到离职日；任职段内没有卡时空档是整段。
    只摆日期与天数，不设「差几天算有问题」的门槛。outside_dates 是任职段外有卡的日子（只有拿到原始打卡时才给，否则为 None）。"""
    if until is None:
        return []
    if outside_dates is not None:
        # 多段任职时，前一段离职后的卡可能落在后一段里，那不算登记日期之外
        outside_dates = {d for d in outside_dates if not any((sp["hireDate"] or d) <= d <= (sp["leaveDate"] or d) for sp in spans)}
    rows = []
    for s in spans:
        hire, leave = s["hireDate"], s["leaveDate"]
        lo, hi = max(hire or date_from, date_from), min(leave or until, until)
        if lo > hi:
            continue
        inside = sorted(d for d in punch_dates if lo <= d <= hi)

        def side(kind: str, registered: str, punch: str | None, gap_from: str, gap_to: str, outside: list[str] | None) -> dict:
            span = (date.fromisoformat(gap_to) - date.fromisoformat(gap_from)).days + 1 if gap_from <= gap_to else 0

            def in_gap(ds: set[str]) -> int:
                return sum(1 for d in ds if gap_from <= d <= gap_to)
            return {"side": kind, "registeredDate": registered, "punchDate": punch, "gapFrom": gap_from if span else None, "gapTo": gap_to if span else None,
                    "gapDays": span, "issueDaysInGap": in_gap(issue_dates), "coveredDaysInGap": in_gap(covered_dates), "punchDatesOutside": outside}
        if hire and date_from <= hire <= until:
            first = inside[0] if inside else None
            before = None if outside_dates is None else sorted(d for d in outside_dates if date_from <= d < hire)
            rows.append(side("hire", hire, first, hire, _shift_day(first, -1) if first else hi, before))
        if leave and date_from <= leave <= until:
            last = inside[-1] if inside else None
            after = None if outside_dates is None else sorted(d for d in outside_dates if leave < d)
            rows.append(side("leave", leave, last, _shift_day(last, 1) if last else lo, leave, after))
    return rows


def boundary_text(b: dict) -> str:
    """一侧的对比，只陈述日期与天数。"""
    zh, punch_zh = ("入职", "首次打卡") if b["side"] == "hire" else ("离职", "最后打卡")
    punch = f"{punch_zh} {b['punchDate']}" if b["punchDate"] else "任职段内没有打卡"
    gap = (f"，相差 {b['gapDays']} 天（{b['gapFrom'][5:]}–{b['gapTo'][5:]}），其中有异常 {b['issueDaysInGap']} 天、有已通过的请假 / 出差 {b['coveredDaysInGap']} 天"
           if b["gapDays"] else "，没有相差")
    outside = "" if not b["punchDatesOutside"] else f"；登记{zh}日{'之前' if b['side'] == 'hire' else '之后'}有卡的日子 {'、'.join(d[5:] for d in b['punchDatesOutside'])}"
    return f"登记{zh} {b['registeredDate']}，{punch}{gap}{outside}"
