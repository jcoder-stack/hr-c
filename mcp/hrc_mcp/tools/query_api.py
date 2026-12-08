import json
import urllib.parse
from typing import Any

from ..backend import HrcApi
from ..text import four_parts
from . import ToolOutcome, ToolSpec

DESCRIPTION = (
    "长尾兜底，只在没有专用工具时用。「解释某天」「解释差异」「列异常」「导出」都有专用工具，它们带业务结论；"
    "本工具只返回原始 JSON，模型得自己解释——那正是会出错的地方。"
    "本工具永远不能写：只有 GET，没有别的方法，也不会有。"
)

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "path": {"type": "string", "description": "只读接口路径，必须以 /api/attendance/ 开头，不含查询串；导出类接口（/export）不支持，请用 hrc_export"},
        "query": {
            "type": "object",
            "description": "查询参数；值是字符串或字符串数组，数组会展开成同名多个参数",
            "additionalProperties": {"oneOf": [{"type": "string"}, {"type": "array", "items": {"type": "string"}}]},
        },
    },
    "required": ["path"],
}

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "outcome": {"type": "string"},
        "path": {"type": "string"},
        "query": {"type": ["object", "null"]},
        "status": {"type": "integer"},
        "shape": {"type": "string"},
        "totalCount": {"type": ["integer", "null"]},
        "truncated": {"type": "boolean"},
        "body": {"type": ["object", "array", "string", "number", "boolean", "null"], "description": "后端原始响应体，原样给出"},
    },
}

NEXT_STEP = "这是原始接口数据，没有业务结论；解释某天用 hrc_explain_day，解释差异用 hrc_reconcile_metrics 的单个数字写法，导出用 hrc_export。"

# 65536 只是防止把整段大响应糊在对话里的技术性截断，不是业务口径
MAX_CHARS = 65536


def _validate_path(path: str) -> str | None:
    if ".." in path:
        return "path 不能包含“..”。"
    if "?" in path:
        return "path 不能带查询串，查询参数请用 query。"
    if not path.startswith("/api/attendance/"):
        return "本工具只能查 /api/attendance/ 开头的接口。"
    if path.endswith("/export") or "/export/" in path:
        return "这是导出接口，导出请用 hrc_export（带下载链接，并会提示数字是否过时）。"
    return None


def _build_params(query: Any) -> list[tuple[str, str]]:
    params: list[tuple[str, str]] = []
    for key, value in (query or {}).items():
        if isinstance(value, list):
            params.extend((key, str(item)) for item in value)
        else:
            params.append((key, str(value)))
    return params


def _echo(path: str, params: list[tuple[str, str]]) -> str:
    return f"GET {path}?{urllib.parse.urlencode(params)}" if params else f"GET {path}"


def _shape(body: Any) -> tuple[str, int | None, int | None]:
    if isinstance(body, dict) and "items" in body:
        items = body.get("items") or []
        if "totalCount" in body:
            return "paged", len(items), body.get("totalCount")
        return "list", len(items), None
    if isinstance(body, list):
        return "list", len(body), None
    return "object", None, None


def _backend_message(body: Any, status: int) -> str:
    # 只取后端给的人话 message，错误码（Attendance:0103xx）不带给模型
    if isinstance(body, dict):
        error = body.get("error")
        if isinstance(error, dict) and error.get("message"):
            return error["message"]
    return f"后端返回状态码 {status}"


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    path = str(arguments.get("path") or "").strip()
    if not path:
        return ToolOutcome("必须给 path（如 /api/attendance/employees）", {"outcome": "bad_input"}, is_error=True)

    validation_error = _validate_path(path)
    if validation_error:
        return ToolOutcome(validation_error, {"outcome": "bad_path", "path": path}, is_error=True)

    query = arguments.get("query")
    params = _build_params(query)
    status, body = await api.get_json(token, path, params or None)
    echo = _echo(path, params)

    if status == 401:
        return ToolOutcome(f"{echo}：令牌无效或已过期", {"outcome": "unauthorized", "path": path, "query": query, "status": status}, is_error=True)
    if status == 403:
        return ToolOutcome(f"{echo}：你的账号没有这个接口的权限", {"outcome": "forbidden", "path": path, "query": query, "status": status}, is_error=True)
    if status == 404:
        return ToolOutcome(f"{echo}：没有这个接口或对象", {"outcome": "not_found", "path": path, "query": query, "status": status}, is_error=True)
    if status != 200:
        return ToolOutcome(f"{echo}：{_backend_message(body, status)}", {"outcome": "error", "path": path, "query": query, "status": status}, is_error=True)

    shape, count, total_count = _shape(body)
    if shape == "paged":
        conclusion = f"返回 分页 totalCount={total_count}，本页 {count} 项"
    elif shape == "list":
        conclusion = f"返回 列表 {count} 项"
    else:
        conclusion = "返回 对象"

    rendered = json.dumps(body, ensure_ascii=False, indent=1)
    truncated = len(rendered) > MAX_CHARS
    if truncated:
        original_length = len(rendered)
        rendered = rendered[:MAX_CHARS] + f"…（已截断，共 {original_length} 字符；缩小 MaxResultCount 或加筛选）"

    structured = {"outcome": "ok", "path": path, "query": query, "status": status, "shape": shape,
                 "totalCount": total_count, "truncated": truncated, "body": body}
    return ToolOutcome(four_parts(echo, conclusion, rendered, NEXT_STEP), structured)


SPEC = ToolSpec(name="hrc_query_api", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Employees", handler=run)
