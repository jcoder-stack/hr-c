import ast
import re
from pathlib import Path

import hrc_mcp

_ROOT = Path(hrc_mcp.__file__).parent
# 「其他」「其她」不是指人
_PRONOUN = re.compile(r"(?<!其)[他她]")


def _docstrings(tree: ast.AST) -> set[int]:
    """模块、类、函数的第一条字符串语句是 docstring，只给开发看，不进给 HR 的文字。"""
    out = set()
    for node in ast.walk(tree):
        if isinstance(node, (ast.Module, ast.ClassDef, ast.FunctionDef, ast.AsyncFunctionDef)) and node.body:
            first = node.body[0]
            if isinstance(first, ast.Expr) and isinstance(first.value, ast.Constant) and isinstance(first.value.value, str):
                out.add(id(first.value))
    return out


def test_hr_facing_text_has_no_gendered_pronouns(knowledge_dir):
    from hrc_mcp.knowledge import AnomalyCauses
    hits = []
    for path in sorted([*(_ROOT / "tools").rglob("*.py"), *(_ROOT / "changes").rglob("*.py")]):
        tree = ast.parse(path.read_text(encoding="utf-8"))
        skip = _docstrings(tree)
        # f-string 的字面部分在 AST 里也是 Constant，一并扫到
        for node in ast.walk(tree):
            if isinstance(node, ast.Constant) and isinstance(node.value, str) and id(node) not in skip and _PRONOUN.search(node.value):
                hits.append(f"{path.relative_to(_ROOT)}:{node.lineno}: {node.value[:60]}")
    # 候选原因库的文字会经 hrc_list_anomaly_causes 原样给到 HR
    hits += [f"{e['id']}.{k}: {v[:60]}" for e in AnomalyCauses.load(knowledge_dir).entries for k, v in e.items() if isinstance(v, str) and _PRONOUN.search(v)]
    assert hits == []
