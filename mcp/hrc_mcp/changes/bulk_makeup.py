"""批量补卡的 change_kind：一次给多人多天的补卡，预览与提交都走后端按条目的批量补卡接口，
判定与网页上传补卡表完全相同（缺不缺这张卡、导出后已补上就跳过、有一处错整批不导）。"""

from datetime import date as _date

from ..labels import label
from ..tools.find_employee import _account
from . import ChangeKind, PreviewResult, register, resolve
from .corrections import PERMISSION, _check_reason

_SIDES = {"上班": 0, "下班": 1}
# 回显只列这么多条，其余给条数；后端判定不受影响
_ECHO_LIMIT = 30


def _md(d: str) -> str:
    parsed = _date.fromisoformat(d[:10])
    return f"{parsed.month}/{parsed.day}"


def _side(raw) -> int:
    if raw not in _SIDES:
        raise resolve.ResolveError(f"side 只能是「上班」或「下班」，收到「{raw}」")
    return _SIDES[raw]


def _date_text(raw) -> str:
    try:
        return _date.fromisoformat(str(raw)).isoformat()
    except (TypeError, ValueError):
        raise resolve.ResolveError(f"日期「{raw}」格式不对，要 YYYY-MM-DD") from None


def _count(raw, where: str) -> bool | None:
    if raw is None or isinstance(raw, bool):
        return raw
    raise resolve.ResolveError(f"{where}的 count_as_makeup 只能是 true / false")


async def _entries(api, token, p) -> tuple[list[dict], list[dict]]:
    """把 HR 说的人和卡转成后端条目；同一个人只认一次，认不出或同名多人直接拒绝，不留半批。"""
    raw = p["entries"]
    if not isinstance(raw, list) or not raw:
        raise resolve.ResolveError("entries 至少要有一条（一人一天一条）")
    shared_reason = (p.get("reason") or "").strip()
    shared_count = _count(p.get("count_as_makeup"), "顶层")
    people: dict[str, dict] = {}
    body, echo = [], []
    for i, e in enumerate(raw, 1):
        query = str(e.get("employee") or "").strip()
        if query not in people:
            people[query] = await resolve.employee(api, token, query)
        emp = people[query]
        account = _account(emp)
        if not account:
            raise resolve.ResolveError(f"第 {i} 条 {emp['name']} 没有企微账号，批量补卡按企微账号认人；这个人用 correction_add_punch 逐张补")
        d = _date_text(e.get("date"))
        punches = e.get("punches") or []
        if not punches:
            raise resolve.ResolveError(f"第 {i} 条 {emp['name']} {d} 没有给任何一张卡（punches）")
        cards = []
        for c in punches:
            card = {"side": _side(c.get("side")), "time": str(c.get("time") or "").strip()}
            if c.get("segment") is not None:
                if not isinstance(c["segment"], int) or c["segment"] < 1:
                    raise resolve.ResolveError(f"第 {i} 条的 segment 要写正整数（第几段），收到「{c['segment']}」")
                card["segment"] = c["segment"]
            cards.append(card)
        reason = _check_reason(e.get("reason") or shared_reason)
        count = _count(e.get("count_as_makeup"), f"第 {i} 条") if e.get("count_as_makeup") is not None else shared_count
        item = {"weComAccount": account, "date": d, "cards": cards, "remark": reason}
        if count is not None:
            item["countAsMakeup"] = count
        body.append(item)
        times = "、".join((f"第{c['segment']}段" if c.get("segment") else "") + f"{'上班' if c['side'] == 0 else '下班'} {c['time']}" for c in cards)
        echo.append({"name": emp["name"], "account": account, "date": d, "line": f"{emp['name']} / {account} {_md(d)} {times}（{'计入' if count else '不计'}补卡次数）"})
    return body, echo


async def _period(api, token, p, first_date: str) -> str:
    code = (p.get("period") or "").strip()
    if code:
        return code
    found = await api.period_for_date(token, first_date)
    if found is None:
        raise resolve.ResolveError(f"{first_date} 这一天不在任何周期里，没法补卡。")
    return found["code"]


def _row(echo: list[dict], row) -> str:
    if row is None or not 1 <= row <= len(echo):
        return "整批"
    e = echo[row - 1]
    return f"第 {row} 条 {e['name']} / {e['account']} {_md(e['date'])}"


async def preview_bulk_makeup(api, token, p, periods):
    entries, echo = await _entries(api, token, p)
    code = await _period(api, token, p, entries[0]["date"])
    preview = await api.preview_bulk_makeup_entries(token, code, {"entries": entries})
    errors = preview.get("errors") or []
    skipped = preview.get("skipped") or []
    cards, people, days = preview.get("cards", 0), preview.get("people", 0), preview.get("days", 0)

    lines = [f"周期 {code}，{len(entries)} 条：将补 {cards} 张卡（{people} 人 {days} 天），跳过 {len(skipped)} 张，错误 {len(errors)} 处"]
    lines += [e["line"] for e in echo[:_ECHO_LIMIT]]
    if len(echo) > _ECHO_LIMIT:
        lines.append(f"……另有 {len(echo) - _ECHO_LIMIT} 条未列出")
    if skipped:
        lines.append("跳过（这张卡已经不缺，不用补）：" + "；".join(f"{_row(echo, s.get('row'))} {s.get('column')} {label('bulk_makeup_skip_reason', s.get('reason'))}" for s in skipped))
    if errors:
        lines.append("错误：" + "；".join(f"{_row(echo, e.get('row'))}{(' ' + e['column']) if e.get('column') else ''}：{e.get('message')}" for e in errors))

    structured = {"periodCode": code, "cards": cards, "people": people, "days": days, "entries": len(entries),
                  "skipped": skipped, "errors": errors, "autoRecalculates": True}
    payload = {"period": code, "body": {"entries": entries}}
    text = "\n".join(lines)
    if errors:
        return PreviewResult(text, structured, payload, block_reason="refused",
                             refuse_basis=f"系统会整批拒绝：有 {len(errors)} 处错误，一张都不会补。",
                             refuse_next="按错误逐条改好（时间写成 HH:MM 或 次日 HH:MM，多段班写明第几段）再整批预览。")
    if cards == 0:
        return PreviewResult(text, structured, payload, block_reason="refused",
                             refuse_basis="系统会拒绝：这批卡此刻都已不缺，没有要补的。",
                             refuse_next="不用再补；要核对就用 hrc_get_employee_period 看这几天。")
    return PreviewResult(text, structured, payload)


async def execute_bulk_makeup(api, token, payload):
    return await api.import_bulk_makeup_entries(token, payload["period"], payload["body"])


register(ChangeKind("bulk_makeup", PERMISSION, preview_bulk_makeup, execute_bulk_makeup,
                    "period?（周期编码，如 2026-11；不给取第一条日期所在周期）, "
                    "entries[]（一人一天一条：employee（姓名或企微账号）, date（YYYY-MM-DD）, "
                    "punches[]（side：上班/下班, time：HH:MM、次日 HH:MM 或 YYYY-MM-DD HH:MM，带秒舍去秒, segment?：第几段，多段班这一侧缺不止一张时必填）, "
                    "count_as_makeup?（是否计入补卡次数，true/false；不给按否）, reason?（至少 5 字，不给用顶层 reason））, "
                    "count_as_makeup?（各条共用）, reason?（各条共用的理由）。"
                    "一次补多人多天用这个；只补一张卡用 correction_add_punch。HR 手里是 Excel 补卡表时让 HR 在网页周期工作台「批量补卡」上传，不要逐条抄进来"))
