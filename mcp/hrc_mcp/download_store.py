import secrets
import time
from dataclasses import dataclass
from typing import Any


@dataclass
class DownloadEntry:
    """后端文件（path + 签发时的令牌，下载时现拉）或 MCP 自己生成的文件（content，下载时直接给，不碰后端）。"""
    user_id: str | None
    kind: str  # monthly | issues | setup_issues | corrections | schedule_override_rows
    path: str  # 后端路径，如 /api/attendance/periods/2026-08/export；content 有值时不用
    params: list[tuple[str, Any]]
    access_token: str  # 签发时 HR 的令牌，下载时用它现拉
    issued_at: float
    content: bytes | None = None
    filename: str = ""
    media_type: str = ""


class DownloadStore:
    """下载令牌一次性、有时效：链接可能被转发或重复点击，第二次一律 404，不另做幂等。进程内即可，容器重启等于全部过期。"""

    def __init__(self, ttl_seconds: int = 600):
        self._ttl = ttl_seconds
        self._entries: dict[str, DownloadEntry] = {}

    # MCP 自己生成的文件，令牌带这个前缀：用过或过期后条目已经不在，失效提示只能从令牌本身看出是哪一类；
    # token_urlsafe 的字母表里没有「.」，不会与后端导出的令牌混淆
    GENERATED_PREFIX = "file."

    def issue(self, entry: DownloadEntry) -> str:
        self._sweep()
        token = (self.GENERATED_PREFIX if entry.content is not None else "") + secrets.token_urlsafe(32)
        entry.issued_at = time.monotonic()
        self._entries[token] = entry
        return token

    @classmethod
    def is_generated(cls, token: str) -> bool:
        return token.startswith(cls.GENERATED_PREFIX)

    def take(self, token: str) -> DownloadEntry | None:
        self._sweep()
        return self._entries.pop(token, None)

    def _sweep(self) -> None:
        now = time.monotonic()
        for k in [k for k, e in self._entries.items() if now - e.issued_at > self._ttl]:
            del self._entries[k]
