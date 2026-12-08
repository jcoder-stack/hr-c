import secrets
import time
from dataclasses import dataclass
from typing import Callable

from .reconcile_sheet import ReportSheet
from .wecom_report import ParsedPerson


@dataclass
class ReconcileLink:
    user_id: str
    user_name: str
    key_id: str | None
    period: str  # yyyy-MM
    expires_at: float  # epoch 秒；签发时按 HR 令牌的剩余有效期定，不会比它长
    upload_id: str = ""  # issue 时生成，签发工具把它交给模型


@dataclass
class ReconcileUpload:
    """只留解析后的人员行和原始表头，不留文件字节；月报不进 HR.C 的库，只在本进程里待到比对完成或到期。"""
    upload_id: str
    user_id: str
    period: str
    header: list[str]
    people: list[ParsedPerson]
    expires_at: float


class ReconcileUploadStore:
    """链接令牌（看页面不消耗，同一个链接可重传覆盖）与已上传的表（按 uploadId，比对完成后删）。进程内即可，重启等于全部作废。"""

    def __init__(self, clock: Callable[[], float] = time.time):
        self._clock = clock
        self._links: dict[str, ReconcileLink] = {}
        self._uploads: dict[str, ReconcileUpload] = {}

    def issue(self, link: ReconcileLink) -> tuple[str, str]:
        self._sweep()
        link.upload_id = secrets.token_urlsafe(16)
        token = secrets.token_urlsafe(32)
        self._links[token] = link
        return token, link.upload_id

    def link(self, token: str) -> ReconcileLink | None:
        self._sweep()
        return self._links.get(token)

    def put(self, token: str, sheet: ReportSheet) -> ReconcileUpload | None:
        link = self.link(token)
        if link is None:
            return None
        upload = ReconcileUpload(link.upload_id, link.user_id, link.period, sheet.header, sheet.people, link.expires_at)
        self._uploads[link.upload_id] = upload
        return upload

    def upload(self, upload_id: str) -> ReconcileUpload | None:
        self._sweep()
        return self._uploads.get(upload_id)

    def discard(self, upload_id: str) -> None:
        self._uploads.pop(upload_id, None)

    def _sweep(self) -> None:
        now = self._clock()
        for k in [k for k, e in self._links.items() if e.expires_at <= now]:
            del self._links[k]
        for k in [k for k, e in self._uploads.items() if e.expires_at <= now]:
            del self._uploads[k]
