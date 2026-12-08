from ...backend import HrcApi
from ...config_text import hm
from ...labels import label
from .. import ToolOutcome
from .common import listing, name_filter, version_text, versions

NOUN = "班次"


def _row(s: dict) -> dict:
    segs = "、".join(f"{hm(x.get('start'))}–{hm(x.get('end'))}" for x in s.get("segments") or [])
    return {"id": s["id"], "code": s.get("code"), "name": s.get("name"), "type": label("shift_type", s.get("type")), "segments": segs,
            "flexWindow": f"{hm(s['flexInStart'])}–{hm(s['flexInEnd'])}" if s.get("flexInStart") else None,
            "lunch": f"{hm(s['lunchStart'])}–{hm(s['lunchEnd'])}" if s.get("lunchStart") else None,
            "restBreaks": "、".join(f"{hm(b['start'])}–{hm(b['end'])}" for b in s.get("restBreaks") or []) or None,
            "requiredPunchCount": s.get("requiredPunchCount"), "workDurationMinutes": s.get("workDurationMinutes"), "lateToleranceMinutes": s.get("lateToleranceMinutes"), "earlyLeaveToleranceMinutes": s.get("earlyLeaveToleranceMinutes"),
            "overtimeStartTime": hm(s["overtimeStartTime"]) if s.get("overtimeStartTime") else None,
            "punchWindow": f"{hm(s.get('punchWindowStart'))}–{hm(s.get('punchWindowEnd'))}" if s.get("punchWindowStart") or s.get("punchWindowEnd") else None,
            "rulesEffectiveFrom": s.get("rulesEffectiveFrom"), "versions": versions(s)}


def _line(r: dict) -> str:
    return (f"{r['name']}（{r['code']}，{r['type']}）{version_text(r)}：班段 {r['segments'] or '无'}" + (f"，弹性到岗 {r['flexWindow']}" if r["flexWindow"] else "") + (f"，午休 {r['lunch']}" if r["lunch"] else "")
            + (f"，班内休息 {r['restBreaks']}" if r["restBreaks"] else "")
            + (f"，日工时 {r['workDurationMinutes']} 分钟" if r["workDurationMinutes"] else "") + f"，迟到容忍 {r['lateToleranceMinutes']} 分钟、早退容忍 {r['earlyLeaveToleranceMinutes']} 分钟"
            + (f"，打卡窗口 {r['punchWindow']}" if r["punchWindow"] else "") + f"，加班起算 {r['overtimeStartTime'] or '未设'}")


async def read(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    query = arguments.get("query") or ""
    match = name_filter(query)
    rows = [_row(s) for s in await api.list_shifts(token) if match(s.get("name"), s.get("code"))]
    lines = [_line(r) for r in rows]
    if len(rows) == 1:
        from ...changes import versions as rule_versions
        rows[0]["versionChanges"] = await rule_versions.history(api, token, "shift", rows[0])
        lines += rows[0]["versionChanges"]
    return listing("shifts", NOUN, query, rows, lines)
