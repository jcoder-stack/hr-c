import asyncio
import time

import httpx
import pytest
import respx

from hrc_mcp.auth import JwksTokenVerifier
from hrc_mcp.mcp_keys import CompositeTokenVerifier, McpKeyExchanger
from tests.conftest import FakeJwkClient

TOKEN_URL = "http://host:8080/auth/connect/token"
KEY = "hrc_" + "A" * 43


class Clock:
    def __init__(self):
        self.now = 1000.0

    def __call__(self):
        return self.now


@pytest.fixture
def key_settings(settings):
    return settings.model_copy(update={"token_url": TOKEN_URL, "mcp_client_secret": "s3cret", "key_cache_seconds": 60})


@pytest.fixture
def exchanger_factory(key_settings, rsa_key):
    def _make(clock=None):
        jwt_verifier = JwksTokenVerifier(key_settings, jwk_client=FakeJwkClient(rsa_key.public_key()))
        return McpKeyExchanger(key_settings, jwt_verifier, clock=clock or Clock())
    return _make


def ok(make_token, **claims):
    return httpx.Response(200, json={"access_token": make_token(mcp_key="key-1", **claims), "token_type": "Bearer", "expires_in": 3600})


@respx.mock
async def test_key_is_exchanged_for_the_owners_token(exchanger_factory, make_token):
    route = respx.post(TOKEN_URL).mock(return_value=ok(make_token))

    token = await exchanger_factory().verify(KEY)

    assert token is not None
    assert token.user_id == "11111111-2222-3333-4444-555555555555"
    assert token.key_id == "key-1"
    assert token.token != KEY  # 转发给后端的是换来的 JWT，不是密钥
    form = dict(httpx.QueryParams(route.calls.last.request.content.decode()))
    assert form == {"grant_type": "urn:hrc:mcp-key", "mcp_key": KEY, "client_id": "HrcMcp", "client_secret": "s3cret",
                    "scope": "profile AttendanceHost"}


@respx.mock
async def test_repeated_calls_within_ttl_exchange_once(exchanger_factory, make_token):
    route = respx.post(TOKEN_URL).mock(return_value=ok(make_token))
    clock = Clock()
    exchanger = exchanger_factory(clock)

    for _ in range(5):
        assert await exchanger.verify(KEY) is not None
    assert route.call_count == 1

    clock.now += 61
    assert await exchanger.verify(KEY) is not None
    assert route.call_count == 2


@respx.mock
async def test_only_a_rejected_key_is_cached_not_a_transient_failure(exchanger_factory, make_token):
    rejected = respx.post(TOKEN_URL, data__contains={"mcp_key": KEY}).mock(return_value=httpx.Response(400, json={"error": "invalid_grant"}))
    exchanger = exchanger_factory()
    assert await exchanger.verify(KEY) is None
    assert await exchanger.verify(KEY) is None
    assert rejected.call_count == 1

    other = "hrc_" + "B" * 43
    flaky = respx.post(TOKEN_URL, data__contains={"mcp_key": other}).mock(side_effect=[httpx.Response(503), httpx.ConnectError("down"), ok(make_token)])
    assert await exchanger.verify(other) is None
    assert await exchanger.verify(other) is None
    assert await exchanger.verify(other) is not None
    assert flaky.call_count == 3


@respx.mock
async def test_token_near_expiry_is_exchanged_again(exchanger_factory, make_token):
    route = respx.post(TOKEN_URL).mock(return_value=ok(make_token, exp=int(time.time()) + 10))
    exchanger = exchanger_factory()

    await exchanger.verify(KEY)
    await exchanger.verify(KEY)
    assert route.call_count == 2


@respx.mock
async def test_concurrent_first_calls_share_one_exchange(exchanger_factory, make_token):
    async def slow(request):
        await asyncio.sleep(0.05)
        return ok(make_token)

    route = respx.post(TOKEN_URL).mock(side_effect=slow)
    exchanger = exchanger_factory()

    results = await asyncio.gather(*(exchanger.verify(KEY) for _ in range(10)))

    assert all(r is not None for r in results)
    assert route.call_count == 1


@respx.mock
async def test_jwt_never_touches_token_endpoint_and_keys_need_key_mode(key_settings, settings, rsa_key, make_token, exchanger_factory):
    route = respx.post(TOKEN_URL).mock(return_value=httpx.Response(500))
    jwt_verifier = JwksTokenVerifier(key_settings, jwk_client=FakeJwkClient(rsa_key.public_key()))

    token = await CompositeTokenVerifier(jwt_verifier, exchanger_factory()).verify_token(make_token())

    assert token is not None and token.key_id is None
    assert route.call_count == 0
    keyless = JwksTokenVerifier(settings, jwk_client=FakeJwkClient(rsa_key.public_key()))
    assert await CompositeTokenVerifier(keyless, None).verify_token(KEY) is None


def test_secret_without_token_url_refuses_to_start(settings, rsa_key):
    broken = settings.model_copy(update={"mcp_client_secret": "s3cret", "token_url": ""})
    with pytest.raises(ValueError):
        McpKeyExchanger(broken, JwksTokenVerifier(broken, jwk_client=FakeJwkClient(rsa_key.public_key())))
