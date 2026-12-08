"""知识库的读取：external/ 是与企微的已知差异（wecom-differences.yaml），internal/ 是系统内部知识（anomaly-causes.yaml）。
解析与校验逻辑在知识库目录里的解析器（mcp/knowledge/*.py）各维护一份，这里按路径装载，不复制代码，避免两边规则漂移。"""
import dataclasses
import importlib.util
import pathlib
import re
from collections.abc import Callable


class KnowledgeError(Exception):
    """知识库装载失败：目录/解析器缺失、yaml 格式或字段校验不通过。进程不该带着半个知识库跑，调用方应让启动失败。"""


def _load_entries(parser_path: pathlib.Path, module_name: str, yaml_path: pathlib.Path):
    spec = importlib.util.spec_from_file_location(module_name, parser_path)
    if spec is None or spec.loader is None:
        raise KnowledgeError(f"知识库装载失败：找不到解析器 {parser_path}")
    module = importlib.util.module_from_spec(spec)
    try:
        spec.loader.exec_module(module)
        return module, module.load(yaml_path)
    except SystemExit as exc:
        # 解析器用 raise SystemExit 报格式 / 字段校验错误
        raise KnowledgeError(f"知识库装载失败：{exc}") from exc
    except Exception as exc:
        raise KnowledgeError(f"知识库装载失败：{exc}") from exc


@dataclasses.dataclass
class KnowledgeBase:
    entries: list[dict]
    metric_names: dict[str, str]
    metrics: set[str]
    shared: dict[str, str]
    # 解析器模块里的 parse_dates，条目的 dates 只在这里拆，MCP 不另写一份
    parse_dates: Callable[[str], list[tuple[str, str]]] | None = None

    @classmethod
    def load(cls, knowledge_dir: str) -> "KnowledgeBase":
        directory = pathlib.Path(knowledge_dir)
        module, entries = _load_entries(directory / "wecom_differences.py", "wecom_differences",
                                        directory / "external" / "wecom-differences.yaml")
        return cls(entries=entries, metric_names=dict(module.METRIC_NAMES), metrics=set(module.METRICS),
                   shared=dict(getattr(module, "SHARED_ENTRIES", {})), parse_dates=getattr(module, "parse_dates", None))

    def for_metric(self, metric: str) -> list[dict]:
        """按 yaml 里的原始顺序返回，顺序本身是编写者刻意安排的（常见差异在前）。次数指标取其对应分钟指标的条目。"""
        source = self.shared.get(metric, metric)
        return [e for e in self.entries if e["metric"] == source]



@dataclasses.dataclass
class AnomalyCauses:
    """异常候选原因库：分析异常时逐条对证的方向；只有往哪查、怎么核实，没有结论。"""
    entries: list[dict]

    @classmethod
    def load(cls, knowledge_dir: str) -> "AnomalyCauses":
        directory = pathlib.Path(knowledge_dir)
        _, entries = _load_entries(directory / "anomaly_causes.py", "anomaly_causes",
                                   directory / "internal" / "anomaly-causes.yaml")
        return cls(entries=entries)


def side(entry: dict) -> str:
    """把 direction 的自然语言归到「我们偏低/偏高/不确定」三类，供工具措辞挑用词。"""
    direction = entry.get("direction", "")
    lower = ("低" in direction) or ("少" in direction)
    higher = ("高" in direction) or ("多" in direction)
    if lower and not higher:
        return "ours_lower"
    if higher and not lower:
        return "ours_higher"
    return "either"


_CODE_LIST = re.compile(r"[DABRSH]\d+(?:\s*[/、,，]\s*[DABRSH]\d+)*")
# 用不会出现在业务文本里的字符占位，好在后续几步分别处理「编号后面跟着说明」「括号里只有编号」等不同写法
_TOKEN = "\x00"
_TOKEN_THEN_EXPLANATION = re.compile(rf"{_TOKEN}[（(]([^（）()]*)[）)]")
_PAREN_IS_ONLY_TOKEN = re.compile(rf"[（(]\s*{_TOKEN}\s*(?:系列)?\s*[）)]")
_SEPARATOR_THEN_TOKEN = re.compile(rf"[，,]\s*{_TOKEN}")
_SEE_TOKEN = re.compile(rf"见\s*{_TOKEN}")
_PR_REFERENCE = re.compile(r"[，,]\s*PR\s*#\d+")
_REMAINING_TOKEN = re.compile(rf"\s*{_TOKEN}\s*")
_MULTI_SPACE = re.compile(r" {2,}")
_SPACE_BETWEEN_CJK = re.compile(r"(?<=[一-鿿])\s+(?=[一-鿿])")
_EDGE_SEPARATORS = re.compile(r"^[\s、，,;；]+|[\s、，,;；]+$")


def strip_codes(text: str) -> str:
    """去掉决策/答复编号（D/A/B/R/S/H + 数字）及其紧邻的括号、分隔、「见」引用或 PR 引用，给 HR 看的话里不出现编号；
    不动其余文字。"""
    text = _CODE_LIST.sub(_TOKEN, text)
    text = _TOKEN_THEN_EXPLANATION.sub(lambda m: m.group(1), text)
    text = _PAREN_IS_ONLY_TOKEN.sub("", text)
    text = _SEPARATOR_THEN_TOKEN.sub("", text)
    text = _SEE_TOKEN.sub("另有条目", text)
    text = _PR_REFERENCE.sub("", text)
    text = _REMAINING_TOKEN.sub(" ", text)
    text = _MULTI_SPACE.sub(" ", text)
    text = _SPACE_BETWEEN_CJK.sub("", text)
    text = _EDGE_SEPARATORS.sub("", text)
    return text.strip()
