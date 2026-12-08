import secrets
import time
from dataclasses import dataclass
from typing import Callable


@dataclass
class UploadEntry:
    user_id: str
    user_name: str
    key_id: str | None
    access_token: str  # 签发时 HR 的令牌，上传时用它调后端；MCP 拿不到 refresh token，所以链接有效期不超过它
    month: str  # yyyy-MM
    expires_at: float  # epoch 秒


class UploadStore:
    """上传令牌：看页面不消耗，后端建好任务才作废；后端因业务原因拒绝时保留，HR 换一组文件在同一个链接上重试。
    每个令牌自带截止时刻（不是统一 TTL），因为它还受 HR 访问令牌剩余有效期约束。进程内即可，容器重启等于全部作废。
    用掉的令牌再记一段时间建出了哪个任务：对话里的导入卡片被宿主重建时，凭链接找回上传结果，不再显示成待上传。"""

    # 技术参数：用掉的令牌记多久；卡片一般当天就看完
    USED_KEEP_SECONDS = 24 * 3600

    def __init__(self, clock: Callable[[], float] = time.time):
        self._clock = clock
        self._entries: dict[str, UploadEntry] = {}
        self._used: dict[str, tuple[str, str, float]] = {}  # 令牌 → (签发给谁, 任务 Id, 记到何时)

    def issue(self, entry: UploadEntry) -> str:
        self._sweep()
        token = secrets.token_urlsafe(32)
        self._entries[token] = entry
        return token

    def peek(self, token: str) -> UploadEntry | None:
        self._sweep()
        return self._entries.get(token)

    def consume(self, token: str, task_id: str | None = None) -> None:
        entry = self._entries.pop(token, None)
        if entry is not None and task_id:
            self._used[token] = (entry.user_id, task_id, self._clock() + self.USED_KEEP_SECONDS)

    def used_task(self, token: str, user_id: str) -> str | None:
        """这个令牌建出的任务；只告诉签发对象本人。"""
        self._sweep()
        used = self._used.get(token)
        return used[1] if used and used[0] == user_id else None

    def _sweep(self) -> None:
        now = self._clock()
        for k in [k for k, e in self._entries.items() if e.expires_at <= now]:
            del self._entries[k]
        for k in [k for k, u in self._used.items() if u[2] <= now]:
            del self._used[k]
