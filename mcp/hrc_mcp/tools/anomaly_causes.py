from ..backend import HrcApi
from ..knowledge import AnomalyCauses
from ..text import four_parts
from . import ToolOutcome, ToolSpec

DESCRIPTION = (
    "异常候选原因库：分析异常前调一次，拿到要逐条对证的原因——每条给数据上是什么样子（看取证工具的哪些字段）、常见反证、HR 怎么核实、核实无误后的处理方向，"
    "以及相关的企微已知差异编号。只有往哪查、怎么核实，没有任何结论；哪条成立要拿 hrc_get_anomaly_landscape / hrc_get_employee_evidence 的数据去对。"
    "编号只在结构化数据里，给 HR 的话不念编号。"
)
INPUT_SCHEMA = {"type": "object", "properties": {}}
_CAUSE = {"type": "object", "properties": {
    "id": {"type": "string"}, "name": {"type": "string"},
    "looks": {"type": "string", "description": "数据上是什么样子：看取证工具的哪些字段"},
    "against": {"type": "string", "description": "常见反证"},
    "verify": {"type": "string", "description": "HR 怎么核实"},
    "fix": {"type": "string", "description": "核实无误后的处理方向；要不要改、改完要不要重算由 HR 决定"},
    "related": {"type": "array", "items": {"type": "string"}, "description": "相关的企微已知差异编号"},
    "relatedAll": {"type": "boolean", "description": "true 表示与所有已知差异相关，此时 related 为空列表"}}}
OUTPUT_SCHEMA = {"type": "object", "properties": {"causes": {"type": ["array", "null"], "items": _CAUSE, "description": "库没装载时为 null"}}}

_NEXT = ("逐条拿取证数据对证：说得通的写成推测并附事实、反证与怎么核实；都对不上的部分不硬套，照实说，并问 HR 要不要继续查。"
         "核实之后发现库里没有的新原因，可以提示 HR 加进知识库。")

CAUSES: AnomalyCauses | None = None


# 库里写「全部」的原因与所有已知差异相关；编号列表只放编号，「全部」单列成布尔值
_ALL = "全部"


def _related(raw: str) -> list[str]:
    if raw.strip() in ("无", "", _ALL):
        return []
    return [r.strip() for r in raw.replace("，", "、").split("、") if r.strip()]


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    if CAUSES is None:
        return ToolOutcome("候选原因库没装载，暂时只能按取证数据直接分析。", {"causes": None}, is_error=True)
    causes = [{**{k: e[k] for k in ("id", "name", "looks", "against", "verify", "fix")}, "related": _related(e["related"]),
               "relatedAll": e["related"].strip() == _ALL} for e in CAUSES.entries]
    names = "、".join(c["name"] for c in causes)
    text = four_parts("异常候选原因库", f"共 {len(causes)} 类：{names}。",
                      "\n".join(f"{c['name']}：看 {c['looks']}" for c in causes), _NEXT)
    return ToolOutcome(text, {"causes": causes})


SPEC = ToolSpec(name="hrc_list_anomaly_causes", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Periods", handler=run)
