import jsonschema

from hrc_mcp.schema import portable
from hrc_mcp.server import TOOLS, _tool

# 与 MCP Inspector --strict 同一套检查：type 不能是数组，每个子 schema 至少有一个约束关键字
_CONSTRAINING = {"type", "enum", "const", "anyOf", "oneOf", "allOf", "not", "properties", "items", "$ref", "required",
                 "additionalProperties", "minimum", "maximum", "pattern", "format", "minItems", "maxItems", "minLength", "maxLength"}


def _problems(schema: dict, path: str) -> list[str]:
    found = []
    if isinstance(schema.get("type"), list):
        found.append(f"{path}: type 是数组")
    if not set(schema) & _CONSTRAINING:
        found.append(f"{path}: 没有约束关键字")
    children = [(f"{path}.{k}", v) for k, v in (schema.get("properties") or {}).items()]
    children += [(f"{path}[]", schema["items"])] if isinstance(schema.get("items"), dict) else []
    children += [(f"{path}.{k}{i}", b) for k in ("anyOf", "oneOf", "allOf") for i, b in enumerate(schema.get(k) or [])]
    children += [(f"{path}.*", schema["additionalProperties"])] if isinstance(schema.get("additionalProperties"), dict) else []
    return found + [p for child_path, child in children for p in _problems(child, child_path)]


def test_every_emitted_tool_schema_is_portable():
    problems = []
    for spec in TOOLS:
        tool = _tool(spec)
        problems += _problems(tool.input_schema, f"{spec.name} input")
        problems += _problems(tool.output_schema, f"{spec.name} output")
    assert problems == []


def test_nullable_union_keeps_constraints_on_the_non_null_branch():
    source = {"type": ["array", "null"], "items": {"type": "object", "properties": {"n": {"type": ["integer", "null"]}}}, "description": "行"}
    converted = portable(source)
    assert converted["description"] == "行"
    assert converted["anyOf"][1] == {"type": "null"}
    for instance, ok in ((None, True), ([{"n": 1}, {"n": None}], True), ([{"n": "x"}], False), ("x", False)):
        assert (jsonschema.Draft202012Validator(converted).is_valid(instance)) is ok
        assert jsonschema.Draft202012Validator(source).is_valid(instance) is ok
