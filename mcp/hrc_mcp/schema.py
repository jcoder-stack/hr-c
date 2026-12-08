"""发出去的工具 schema 统一成可移植写法：可空字段源码里写成 type 数组（["object", "null"]）读起来短，
但把 schema 映射到单一 type 方言的客户端（如 Gemini 函数声明用的 OpenAPI 子集）可能拒绝整个工具，所以在发出前拆成 anyOf。"""
from typing import Any

# 留在外层的注解；其余关键字（items、properties、enum……）只约束非 null 的那一支
_ANNOTATIONS = ("title", "description", "default", "examples", "deprecated")


def portable(schema: Any) -> Any:
    if isinstance(schema, list):
        return [portable(s) for s in schema]
    if not isinstance(schema, dict):
        return schema
    node = {k: portable(v) if k != "enum" and k != "const" else v for k, v in schema.items()}
    types = node.get("type")
    if not isinstance(types, list):
        return node
    outer = {k: node.pop(k) for k in _ANNOTATIONS if k in node}
    node.pop("type")
    return {**outer, "anyOf": [{"type": t} if t == "null" else {"type": t, **node} for t in types]}
