import secrets
import time
from dataclasses import dataclass


@dataclass
class PreviewEntry:
    kind: str
    payload: dict
    summary: dict
    issued_at: float


class PreviewStore:
    """预览令牌一次性、有时效：模型重试、HR 说两遍「好」、网络重发，第二次一律被拒，不另做幂等。进程内即可，容器重启等于全部过期。"""

    def __init__(self, ttl_seconds: int = 600):
        self._ttl = ttl_seconds
        self._entries: dict[str, PreviewEntry] = {}

    def issue(self, kind: str, payload: dict, summary: dict) -> str:
        self._sweep()
        token = secrets.token_urlsafe(32)
        self._entries[token] = PreviewEntry(kind, payload, summary, time.monotonic())
        return token

    def take(self, token: str) -> PreviewEntry | None:
        self._sweep()
        return self._entries.pop(token, None)

    def _sweep(self) -> None:
        now = time.monotonic()
        for k in [k for k, e in self._entries.items() if now - e.issued_at > self._ttl]:
            del self._entries[k]
