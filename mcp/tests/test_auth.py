import time

from hrc_mcp.auth import JwksTokenVerifier
from tests.conftest import FakeJwkClient


async def test_valid_token_yields_user_and_scopes_with_or_without_issuer_slash(settings, rsa_key, make_token):
    verifier = JwksTokenVerifier(settings, jwk_client=FakeJwkClient(rsa_key.public_key()))

    token = await verifier.verify_token(make_token())

    assert token is not None
    assert token.user_id == "11111111-2222-3333-4444-555555555555"
    assert token.user_name == "测试用户"
    assert token.scopes == ["openid", "profile", "AttendanceHost"]
    assert token.client_id == "mcp_abc"
    assert await verifier.verify_token(make_token(iss=settings.issuer + "/")) is not None


async def test_wrong_audience_expired_or_garbage_is_rejected(settings, rsa_key, make_token):
    verifier = JwksTokenVerifier(settings, jwk_client=FakeJwkClient(rsa_key.public_key()))

    assert await verifier.verify_token(make_token(aud=["SomethingElse"])) is None
    assert await verifier.verify_token(make_token(exp=int(time.time()) - 5)) is None
    assert await verifier.verify_token("not-a-jwt") is None


async def test_resource_binding_when_enabled(rsa_key, make_token, settings):
    strict = settings.model_copy(update={"validate_token_resource": True})
    verifier = JwksTokenVerifier(strict, jwk_client=FakeJwkClient(rsa_key.public_key()))

    ok = await verifier.verify_token(make_token(aud=["AttendanceHost", settings.resource_url]))
    assert ok is not None and ok.resource == settings.resource_url
    assert await verifier.verify_token(make_token(aud=["AttendanceHost"])) is None
