import asyncio
import hashlib
import time
from typing import Callable

import httpx
from mcp.server.auth.provider import TokenVerifier

from .auth import HrcAccessToken
from .settings import Settings

KEY_PREFIX = "hrc_"
GRANT_TYPE = "urn:hrc:mcp-key"
# JWT 剩余有效期不足这么多秒就重新换，免得刚交给后端就过期
_EXPIRY_MARGIN_SECONDS = 30
# 缓存条目超过这个数时顺手清掉过期的，防止一串不同的坏密钥把字典撑大
_PRUNE_ABOVE = 256


class McpKeyExchanger:
    """拿 MCP 密钥到主站换普通 access token，按密钥缓存。

    主站明确拒绝（4xx）的结果同样缓存一个周期，免得坏密钥反复打 token 端点；连不上或 5xx 不缓存，主站恢复后立刻可用。
    缓存键是密钥的哈希，明文密钥只出现在发往主站的请求体里。
    """

    def __init__(self, settings: Settings, jwt_verifier: TokenVerifier, transport: httpx.AsyncBaseTransport | None = None,
                 clock: Callable[[], float] = time.monotonic):
        if not settings.token_url:
            raise ValueError("配置了 HRC_MCP_CLIENT_SECRET 就必须同时配置 HRC_TOKEN_URL")
        self._settings = settings
        self._jwt = jwt_verifier
        self._client = httpx.AsyncClient(timeout=10.0, transport=transport)
        self._clock = clock
        self._entries: dict[str, tuple[float, HrcAccessToken | None]] = {}
        self._locks: dict[str, asyncio.Lock] = {}

    async def verify(self, key: str) -> HrcAccessToken | None:
        digest = hashlib.sha256(key.encode()).hexdigest()
        hit = self._fresh(digest)
        if hit is not None:
            return hit[1]
        async with self._locks.setdefault(digest, asyncio.Lock()):
            hit = self._fresh(digest)
            if hit is not None:
                return hit[1]
            token, cacheable = await self._exchange(key)
            if cacheable:
                self._store(digest, token)
            return token

    def _fresh(self, digest: str) -> tuple[float, HrcAccessToken | None] | None:
        hit = self._entries.get(digest)
        if hit is None or hit[0] <= self._clock():
            return None
        token = hit[1]
        if token is not None and token.expires_at is not None and token.expires_at <= time.time() + _EXPIRY_MARGIN_SECONDS:
            return None
        return hit

    def _store(self, digest: str, token: HrcAccessToken | None) -> None:
        now = self._clock()
        if len(self._entries) > _PRUNE_ABOVE:
            for k in [k for k, (until, _) in self._entries.items() if until <= now]:
                del self._entries[k]
                self._locks.pop(k, None)
        self._entries[digest] = (now + self._settings.key_cache_seconds, token)

    async def _exchange(self, key: str) -> tuple[HrcAccessToken | None, bool]:
        form = {
            "grant_type": GRANT_TYPE,
            "mcp_key": key,
            "client_id": self._settings.mcp_client_id,
            "client_secret": self._settings.mcp_client_secret,
            "scope": "profile AttendanceHost",
        }
        try:
            response = await self._client.post(self._settings.token_url, data=form)
        except httpx.HTTPError:
            return None, False
        if response.status_code >= 500:
            return None, False
        if response.status_code != 200:
            return None, True
        access_token = response.json().get("access_token")
        if not access_token:
            return None, True
        return await self._jwt.verify_token(access_token), True


class CompositeTokenVerifier(TokenVerifier):
    """hrc_ 开头的是 MCP 密钥，拿去换令牌；其余按 OAuth access token 原样校验。exchanger 为 None 表示没开密钥模式。"""

    def __init__(self, jwt_verifier: TokenVerifier, exchanger: McpKeyExchanger | None):
        self._jwt = jwt_verifier
        self._exchanger = exchanger

    async def verify_token(self, token: str):
        if token.startswith(KEY_PREFIX):
            return await self._exchanger.verify(token) if self._exchanger else None
        return await self._jwt.verify_token(token)
