import hashlib
import time

from .backend import HrcApi


class PermissionCache:
    """tools/list 按当前用户的 ABP 权限过滤，权限来自 application-configuration；按令牌缓存，权限被改最多晚一个 TTL 生效，后端自己还会再拦一次。"""

    def __init__(self, api: HrcApi, ttl_seconds: int):
        self._api = api
        self._ttl = ttl_seconds
        self._entries: dict[str, tuple[float, set[str], dict]] = {}

    async def granted(self, token: str) -> set[str]:
        return (await self._load(token))[0]

    async def current_user(self, token: str) -> dict:
        return (await self._load(token))[1]

    async def _load(self, token: str) -> tuple[set[str], dict]:
        key = hashlib.sha256(token.encode()).hexdigest()
        now = time.monotonic()
        hit = self._entries.get(key)
        if hit and hit[0] > now:
            return hit[1], hit[2]
        config = await self._api.application_configuration(token)
        granted = {name for name, ok in (config.get("auth", {}).get("grantedPolicies") or {}).items() if ok}
        user = config.get("currentUser") or {}
        self._entries[key] = (now + self._ttl, granted, user)
        return granted, user
