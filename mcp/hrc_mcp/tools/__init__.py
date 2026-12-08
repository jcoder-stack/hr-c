from dataclasses import dataclass, field
from typing import Any, Awaitable, Callable

from ..backend import HrcApi


@dataclass
class ToolOutcome:
    text: str
    structured: dict[str, Any] = field(default_factory=dict)
    is_error: bool = False
    # 客户端能渲染交互视图时替代 text：视图已经画出了数据，文字只需交代口径与下一步
    app_text: str | None = None


@dataclass
class ToolSpec:
    name: str
    description: str
    input_schema: dict[str, Any]
    output_schema: dict[str, Any]
    permission: str
    handler: Callable[[HrcApi, str, dict[str, Any]], Awaitable[ToolOutcome]]
    # 除 permission 外，持有其中任一权限也能看到并调用；每个具体操作仍由后端在提交时校验
    any_of: tuple[str, ...] = ()
    # 工具结果由这个 ui:// 资源渲染成交互视图
    ui_uri: str | None = None
