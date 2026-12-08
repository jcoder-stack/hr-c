"""像 MCP 客户端一样，把工具返回的 structuredContent 对着 outputSchema 校验；声明与实际不一致时客户端会整个调用拒收。"""

from jsonschema import Draft202012Validator

from hrc_mcp.server import _tool
from hrc_mcp.tools import ToolOutcome, ToolSpec


def assert_matches_output_schema(spec: ToolSpec, outcome: ToolOutcome) -> None:
    # 与 server.py 发出去的一致：answer 排在最前，schema 也由 _tool 补上 answer
    schema = _tool(spec).output_schema
    payload = {"answer": outcome.text, **outcome.structured}
    errors = sorted(Draft202012Validator(schema).iter_errors(payload), key=lambda e: list(e.path))
    assert not errors, "; ".join(f"{'/'.join(map(str, e.path)) or '<root>'}: {e.message}" for e in errors)
