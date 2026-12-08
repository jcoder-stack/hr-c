import time

import httpx
import jwt

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import bulk_import, bulk_import_link
from hrc_mcp.upload_store import UploadStore

BASE = "http://host:8080"


def tok(exp_in=3600, **extra):
    return jwt.encode({"sub": "u1", "name": "HR 甲", "exp": int(time.time()) + exp_in, **extra}, "k" * 32, algorithm="HS256")


def setup(resource="https://hr.example/mcp", ttl=1800):
    bulk_import_link.STORE = UploadStore()
    bulk_import_link.RESOURCE_URL = resource
    bulk_import_link.TTL_SECONDS = ttl


async def test_a_month_with_no_open_task_gets_a_link_bound_to_the_month(mock_api):
    # 走真正登记的 hrc_bulk_import：没有未结束的任务时发链接
    setup()
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(204))

    out = await bulk_import.run(HrcApi(BASE), tok(mcp_key="key-1"), {"month": "2026-09"})

    assert out.structured["outcome"] == "issued"
    url = out.structured["uploadUrl"]
    assert url.startswith("https://hr.example/mcp/upload/") and url in out.text
    entry = bulk_import_link.STORE.peek(url.rsplit("/", 1)[1])
    assert entry.month == "2026-09" and entry.user_id == "u1" and entry.key_id == "key-1"
    assert entry.expires_at <= time.time() + 1800 + 1


async def test_link_never_outlives_the_access_token(mock_api):
    setup()
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(204))
    token = tok(exp_in=300)

    out = await bulk_import_link.run(HrcApi(BASE), token, {"month": "2026-09"})
    expiring = await bulk_import_link.run(HrcApi(BASE), tok(exp_in=30), {"month": "2026-09"})

    entry = bulk_import_link.STORE.peek(out.structured["uploadUrl"].rsplit("/", 1)[1])
    assert entry.expires_at <= jwt.decode(token, options={"verify_signature": False})["exp"] - 60
    assert expiring.is_error and "uploadUrl" not in expiring.structured


async def test_refuses_without_https(mock_api):
    setup(resource="http://10.0.0.10/mcp")

    out = await bulk_import_link.run(HrcApi(BASE), tok(), {"month": "2026-09"})

    assert out.is_error and "https" in out.text


async def test_month_must_come_from_hr(mock_api):
    setup()

    out = await bulk_import_link.run(HrcApi(BASE), tok(), {})

    assert out.is_error and "问 HR" in out.text


async def test_an_unfinished_task_blocks_a_new_link(mock_api):
    setup()
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(200, json={
        "id": "t0", "status": 1, "month": "2026-08-01", "files": [{"fileName": "a.xlsx", "items": []}]}))

    out = await bulk_import_link.run(HrcApi(BASE), tok(), {"month": "2026-09"})

    assert out.structured["outcome"] == "active_task" and out.structured["taskId"] == "t0"
    assert "待确认" in out.text and "hrc_bulk_import" in out.text and "uploadUrl" not in out.structured
