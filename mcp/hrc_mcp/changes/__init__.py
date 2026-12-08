from dataclasses import dataclass
from typing import Any, Awaitable, Callable

from ..backend import HrcApi
from ..periods import Period


@dataclass
class PreviewResult:
    text_summary: str
    structured: dict[str, Any]
    payload: dict[str, Any]
    blocked: bool = False
    block_reason: str = ""
    # 拒绝时的依据与下一步；留空用通用文案
    refuse_basis: str = ""
    refuse_next: str = ""
    # 预览成功但有一部分登记不上时，放在提交说明之前的那句
    next_prefix: str = ""


@dataclass
class ChangeKind:
    name: str
    permission: str
    preview: Callable[[HrcApi, str, dict, list[Period]], Awaitable[PreviewResult]]
    execute: Callable[[HrcApi, str, dict], Awaitable[dict]]
    params_doc: str = ""
    # 预览要不要读考勤周期（需要 Attendance.Periods）；只有导入权限的 HR 预览批量导入时不该为此被拒
    needs_periods: bool = True


REGISTRY: dict[str, ChangeKind] = {}


def register(kind: ChangeKind) -> ChangeKind:
    REGISTRY[kind.name] = kind
    return kind


def kind_permissions() -> tuple[str, ...]:
    """任一 change kind 所需的权限；持有其一就该看得到预览 / 提交两个工具。在函数里 import 各模块，避开包初始化时的循环导入。"""
    from . import accounts, assignments, bulk_imports, bulk_makeup, calendars, config, corrections, creation, group_hours, overrides, request_policies, rules, settings, tags, termination, versions  # noqa: F401
    return tuple(sorted({k.permission for k in REGISTRY.values()}))
