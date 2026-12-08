import asyncio
import ssl
from typing import Any, Protocol

import jwt
from mcp.server.auth.provider import AccessToken, TokenVerifier

from .settings import Settings


class SigningKeyProvider(Protocol):
    def get_signing_key_from_jwt(self, token: str) -> Any: ...


class HrcAccessToken(AccessToken):
    user_id: str
    user_name: str
    # 经 MCP 密钥换来的令牌带 mcp_key claim（密钥 Id），审计用它区分 OAuth 与哪一把密钥
    key_id: str | None = None


class JwksTokenVerifier(TokenVerifier):
    """按标准资源服务器的做法本地校验访问令牌：签名、iss、exp、aud。ABP 的 OpenIddict 关闭了访问令牌加密，令牌是可读 JWT。"""

    def __init__(self, settings: Settings, jwk_client: SigningKeyProvider | None = None):
        self._settings = settings
        self._jwks = jwk_client or jwt.PyJWKClient(
            settings.jwks_url,
            cache_keys=True,
            ssl_context=ssl._create_unverified_context() if settings.jwks_insecure else None,
        )
        bare = settings.issuer.rstrip("/")
        # OpenIddict 发出的 iss 带尾斜杠，配置里未必带
        self._issuers = [bare, bare + "/"]

    async def verify_token(self, token: str) -> HrcAccessToken | None:
        try:
            key = await asyncio.to_thread(self._jwks.get_signing_key_from_jwt, token)
            claims = jwt.decode(
                token,
                key.key,
                algorithms=["RS256"],
                audience=self._settings.audience,
                issuer=self._issuers,
                options={"require": ["exp", "sub", "aud", "iss"]},
            )
        except jwt.PyJWTError:
            return None

        audiences = claims["aud"] if isinstance(claims["aud"], list) else [claims["aud"]]
        resource = self._settings.resource_url if self._settings.resource_url in audiences else None
        if self._settings.validate_token_resource and resource is None:
            return None

        scope = claims.get("scope", "")
        scopes = scope.split() if isinstance(scope, str) else list(scope)
        return HrcAccessToken(
            token=token,
            client_id=str(claims.get("client_id", "")),
            scopes=scopes,
            expires_at=int(claims["exp"]),
            resource=resource,
            user_id=str(claims["sub"]),
            user_name=str(claims.get("name") or claims.get("preferred_username") or claims["sub"]),
            key_id=str(claims["mcp_key"]) if claims.get("mcp_key") else None,
        )


def unverified_claims(token: str) -> dict:
    """只解码不验签：工具拿到的令牌已经由 verifier 验过签，这里只是取 sub / exp / name / mcp_key 用。"""
    return jwt.decode(token, options={"verify_signature": False})
