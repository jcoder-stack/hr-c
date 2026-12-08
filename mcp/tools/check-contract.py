#!/usr/bin/env python3
"""校验 MCP server 用到的后端契约还在不在。

    python3 tools/check-contract.py      # 在 mcp/ 目录执行

读 hrc_mcp/contract.py 的 ENDPOINTS，对着宿主 swagger 逐个核对：端点与方法还在、每个入参还认、
返回体里读的每个字段还在（沿 $ref / allOf / items 走）。MCP 是 Python，后端改一个字段名不会编译红，
只会在生产环境变成一个 None——发布前必跑。

前置：宿主在 https://localhost:44352 跑着（swagger 是唯一可信基准，不读源码）。
"""
import os
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
BASE = os.environ.get("ATTENDANCE_BASE", "https://localhost:44352")


def swagger():
    import httpx

    pw = os.environ.get("ATTENDANCE_ADMIN_PASSWORD", "1q2w3E*")
    tok = httpx.post(f"{BASE}/connect/token", data={
        "grant_type": "password", "client_id": "AttendanceHost_App",
        "username": "admin", "password": pw, "scope": "AttendanceHost",
    }, verify=False, timeout=30)
    tok.raise_for_status()
    r = httpx.get(f"{BASE}/swagger/v1/swagger.json", headers={"Authorization": "Bearer " + tok.json()["access_token"]}, verify=False, timeout=60)
    r.raise_for_status()
    return r.json()


def resolve_path(spec, method, path):
    """先按精确路径匹配，找不到再退化为模板扫描。

    只有 swagger 侧的段允许是 `{...}` 占位符：如果双向都当占位符，
    `/api/x/{id}` 和 `/api/x/by-employees` 这类同段数的兄弟路径会互相认成对方。
    """
    method = method.lower()
    exact = spec["paths"].get(path, {})
    if method in exact:
        return exact[method]

    want = [p for p in path.split("?")[0].split("/") if p]
    for cand, ops in spec["paths"].items():
        got = [p for p in cand.split("/") if p]
        if len(got) == len(want) and all(g.startswith("{") or g == w for g, w in zip(got, want)):
            op = ops.get(method)
            if op:
                return op
    return None


def missing_query(op, names):
    have = {p["name"].lower() for p in op.get("parameters", []) if p.get("in") == "query"}
    return [n for n in names if n.lower() not in have]


def _deref(spec, node):
    while isinstance(node, dict) and "$ref" in node:
        node = spec["components"]["schemas"][node["$ref"].split("/")[-1]]
    if isinstance(node, dict) and "allOf" in node:
        merged = {"type": "object", "properties": {}}
        for part in node["allOf"]:
            merged["properties"].update(_deref(spec, part).get("properties", {}))
        return merged
    return node or {}


def _walk(spec, node, segments):
    node = _deref(spec, node)
    if not segments:
        return True
    head, rest = segments[0], segments[1:]
    is_array = head.endswith("[]")
    name = head[:-2] if is_array else head
    prop = (node.get("properties") or {}).get(name)
    if prop is None:
        return False
    prop = _deref(spec, prop)
    if is_array:
        if prop.get("type") != "array":
            return False
        prop = prop.get("items", {})
    return _walk(spec, prop, rest)


def _response_schema(op):
    """取 200 响应的 schema；返回体为空（如 204，或 swagger 未标注）时是 None。"""
    content = ((op.get("responses") or {}).get("200") or {}).get("content") or {}
    return (content.get("application/json") or next(iter(content.values()), {})).get("schema")


def missing_fields(spec, op, dotted_paths):
    schema = _response_schema(op)
    if schema is None:
        # 没有 schema 无法核对字段——留给调用方决定怎么呈现，这里不能把「没有 schema」和
        # 「字段确实丢了」混为一谈，否则会把可空返回的端点全部误判为失效。
        return []
    return [p for p in dotted_paths if not _walk(spec, schema, p.split("."))]


def main():
    from hrc_mcp.contract import ENDPOINTS

    spec = swagger()
    bad = 0
    for ep in ENDPOINTS:
        label = f"{ep.method} {ep.path}"
        op = resolve_path(spec, ep.method, ep.path)
        if op is None:
            print(f"✗ {label}\n    端点不存在")
            bad += 1
            continue

        problems = [f"入参不认：{n}" for n in missing_query(op, ep.query)]
        no_schema = bool(ep.response) and _response_schema(op) is None
        if no_schema:
            note = "响应无 schema，跳过字段核对"
        else:
            problems += [f"返回里没有：{f}" for f in missing_fields(spec, op, ep.response)]
            note = None

        if problems:
            print(f"✗ {label}\n    " + "\n    ".join(problems))
            bad += 1
        else:
            print(f"✓ {label}" + (f"（{note}）" if note else ""))
    print(f"\n{len(ENDPOINTS)} 个端点，{bad} 个失效")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
