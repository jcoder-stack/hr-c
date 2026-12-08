from datetime import date, datetime

from ...backend import HrcApi
from ...days import TENANT_TZ
from ...text import four_parts
from .. import ToolOutcome

CHAIN = "手工分配 > 企微规则 > 花名册 > 标签规则 > 部门规则 > 默认组"


def today() -> str:
    return datetime.now(TENANT_TZ).date().isoformat()


def is_date(text: str) -> bool:
    try:
        date.fromisoformat(text)
    except ValueError:
        return False
    return len(text) == 10


def name_filter(query: str | None):
    q = (query or "").strip().lower()
    return lambda *names: not q or any(q in (n or "").lower() for n in names)


async def group_names(api: HrcApi, token: str, group_ids: set[str]) -> dict[str, str]:
    # 只按需逐个取名，不拉整张考勤组列表——避免为了显示几个规则的目标组，多打一个跟结论无关的接口
    return {gid: (await api.get_group(token, gid))["name"] for gid in group_ids if gid}


def listing(what: str, noun: str, query: str, rows: list[dict], lines: list[str], *, empty_next: str = "确认名字，或去掉过滤。", note: str = "") -> ToolOutcome:
    echo = noun + (f"（含「{query}」）" if query else "")
    if not rows:
        return ToolOutcome(four_parts(echo, f"没有{noun}。", "配置为空或没有匹配。", empty_next), {"what": what, "items": [], "outcome": "none"})
    return ToolOutcome(four_parts(echo, f"共 {len(rows)} 条：", "\n".join(f"  - {l}" for l in lines) + (f"\n{note}" if note else ""),
                                  "要改哪一条，告诉我改成什么，我用 hrc_preview_change 先算影响。"), {"what": what, "items": rows, "outcome": "ok"})


def versions(row: dict) -> list[dict]:
    """考勤组、班次的规则版本：生效日为空的是从一开始的那一版。"""
    return [{"effectiveFrom": v.get("effectiveFrom"), "name": v.get("name")} for v in row.get("versions") or []]


def version_text(r: dict) -> str:
    """只有一版时不提版本；分了版本就说今天在用哪一版、共有哪几版，改的时候要说从哪天起。"""
    vs = r["versions"]
    if not any(v["effectiveFrom"] for v in vs):
        return ""
    today = f"{r['rulesEffectiveFrom']} 起的一版" if r["rulesEffectiveFrom"] else "从一开始的一版"
    return f"〔今天在用{today}；共 {len(vs)} 版：" + "、".join(f"{v['effectiveFrom']} 起" if v["effectiveFrom"] else "从一开始" for v in vs) + "〕"
