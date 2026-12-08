from ...backend import HrcApi
from ...labels import label, options
from ...text import four_parts
from .. import ToolOutcome

NOUN = "导入映射"
_NEXT = "要补或改映射在【配置】→【导入映射】页，MCP 不能改；企微考勤规则名对到哪个考勤组，在【配置】→【企微规则对应】页登记。"


async def read(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    mapping = (await api.leave_type_map(token) or {}).get("map") or {}
    rows = [{"wecomName": name, "leaveType": label("leave_type", leave)} for name, leave in sorted(mapping.items())]
    mapped = {r["leaveType"] for r in rows}
    unmapped = [t for t in options("leave_type") if t not in mapped]
    out = {"what": "import_mappings", "items": rows, "unmappedLeaveTypes": unmapped}
    if not rows:
        return ToolOutcome(four_parts("企微请假类型映射", "没有任何请假类型映射。", "导入请假时每一行都对不上假别，导入时都会失败，原因是「请假类型未映射」。", _NEXT), {**out, "outcome": "none"})
    basis = "\n".join(f"  - 企微「{r['wecomName']}」 → {r['leaveType']}" for r in rows)
    basis += (f"\n没有企微名称映射到的系统假别：{'、'.join(unmapped)}。" if unmapped else "") + "\n企微导出里的请假类型不在上面的，导入时那一行记为失败，原因是「请假类型未映射」，要先补映射再重导。"
    return ToolOutcome(four_parts("企微请假类型映射", f"共 {len(rows)} 条映射（企微请假类型原文 → 系统假别）。", basis, _NEXT), {**out, "outcome": "ok"})
