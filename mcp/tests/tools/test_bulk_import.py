import time

import httpx
import jwt

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import bulk_import, bulk_import_link, get_bulk_import
from hrc_mcp.upload_store import UploadStore
from tests.test_bulk import task

BASE = "http://host:8080"


def tok():
    return jwt.encode({"sub": "u1", "name": "HR 甲", "exp": int(time.time()) + 3600}, "k" * 32, algorithm="HS256")


def setup():
    bulk_import_link.STORE = UploadStore()
    bulk_import_link.RESOURCE_URL = get_bulk_import.RESOURCE_URL = "https://hr.example/mcp"


async def test_an_open_task_is_shown_instead_of_a_link(mock_api):
    # 同一时间只能有一个批量导入：HR 说导新的月份时先讲没结束的那个，不再发链接
    setup()
    mock_api.get("/api/attendance/bulk-imports/active").mock(return_value=httpx.Response(200, json=task()))

    new_month = await bulk_import.run(HrcApi(BASE), tok(), {"month": "2026-10"})
    no_month = await bulk_import.run(HrcApi(BASE), tok(), {})

    assert new_month.structured["taskId"] == "t1" and "uploadUrl" not in new_month.structured
    assert "没结束" in new_month.text and "bulk_import_discard" in new_month.text
    assert no_month.structured["status"] == "待确认" and "没结束" not in no_month.text
