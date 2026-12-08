import json
import time

import httpx
import respx
from tempfile import SpooledTemporaryFile

from hrc_mcp import server
from hrc_mcp.upload_store import UploadEntry
from tests.test_server import BASE, make_client

XLSX = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"


def issue(month="2026-09"):
    return server.UPLOADS.issue(UploadEntry("u1", "HR 甲", "key-1", "hr-token", month, time.time() + 600))


def files(*names, size=10):
    return [("files", (n, b"P" * size, XLSX)) for n in names]


def test_page_shows_month_is_not_cacheable_and_does_not_use_up_the_link(settings, rsa_key):
    with make_client(settings, rsa_key) as client:
        t = issue()
        page = client.get(f"/mcp/upload/{t}")
        assert "2026-09" in page.text
        assert page.headers["cache-control"] == "no-store" and page.headers["referrer-policy"] == "no-referrer"
        assert client.get(f"/mcp/upload/{t}").status_code == 200
        assert client.get("/mcp/upload/nope").status_code == 404
        assert client.post("/mcp/upload/nope", files=files("a.xlsx")).status_code == 404


@respx.mock
def test_upload_forwards_files_drops_lock_files_and_uses_up_the_link(settings, rsa_key, capsys):
    route = respx.post(f"{BASE}/api/attendance/bulk-imports").mock(return_value=httpx.Response(200, json={"id": "t1", "status": 0}))
    with make_client(settings, rsa_key) as client:
        t = issue()
        r = client.post(f"/mcp/upload/{t}", files=files("打卡.xlsx", "~$打卡.xlsx", "请假.xlsx"))
        assert r.status_code == 200 and r.json()["fileCount"] == 2 and r.json()["droppedLockFiles"] == 1
        assert r.json()["taskUrl"].endswith("/imports/bulk/t1")
        body = route.calls.last.request.content
        assert route.calls.last.request.headers["authorization"] == "Bearer hr-token"
        assert body.count(b'name="Files"') == 2 and "~$".encode() not in body
        assert b'name="Month"\r\n\r\n2026-09-01' in body
        assert client.post(f"/mcp/upload/{t}", files=files("x.xlsx")).status_code == 404
    audit = [json.loads(l) for l in capsys.readouterr().out.splitlines() if l.startswith("{")]
    assert audit[-1]["tool"] == "upload" and audit[-1]["ok"] is True and audit[-1]["key_id"] == "key-1"
    assert audit[-1]["arguments"]["fileCount"] == 2 and "打卡" not in json.dumps(audit[-1], ensure_ascii=False)


@respx.mock
def test_business_rejection_keeps_the_link_for_a_retry(settings, rsa_key):
    route = respx.post(f"{BASE}/api/attendance/bulk-imports")
    route.side_effect = [httpx.Response(403, json={"error": {"code": "Attendance:010416", "message": "一次最多上传 20 个文件、合计不超过 60 MB"}}),
                         httpx.Response(200, json={"id": "t2", "status": 0})]
    with make_client(settings, rsa_key) as client:
        t = issue()
        first = client.post(f"/mcp/upload/{t}", files=files("a.xlsx"))
        assert first.status_code == 422 and "60 MB" in first.json()["message"] and "Attendance:" not in first.json()["message"]
        assert client.post(f"/mcp/upload/{t}", files=files("a.xlsx")).json()["taskId"] == "t2"


@respx.mock
def test_expired_login_uses_up_the_link(settings, rsa_key):
    respx.post(f"{BASE}/api/attendance/bulk-imports").mock(return_value=httpx.Response(401))
    with make_client(settings, rsa_key) as client:
        t = issue()
        r = client.post(f"/mcp/upload/{t}", files=files("a.xlsx"))
        assert r.status_code == 401 and "重新要一个上传链接" in r.json()["message"]
        assert client.get(f"/mcp/upload/{t}").status_code == 404


def test_only_lock_files_or_no_content_type_is_a_400_that_never_reaches_the_backend(settings, rsa_key):
    with respx.mock(assert_all_called=False) as mock:
        route = mock.post(f"{BASE}/api/attendance/bulk-imports")
        with make_client(settings, rsa_key) as client:
            r = client.post(f"/mcp/upload/{issue()}", files=files("~$a.xlsx"))
            bare = client.post(f"/mcp/upload/{issue()}", content=b"abc")
        assert r.status_code == 400 and not route.called
        assert bare.status_code == 400 and bare.json()["ok"] is False


@respx.mock
def test_large_files_stay_in_memory(settings, rsa_key, monkeypatch):
    rolled = []

    class Watch(SpooledTemporaryFile):
        def rollover(self):
            rolled.append(True)
            super().rollover()

    monkeypatch.setattr("starlette.formparsers.SpooledTemporaryFile", Watch)
    respx.post(f"{BASE}/api/attendance/bulk-imports").mock(return_value=httpx.Response(200, json={"id": "t1", "status": 0}))
    with make_client(settings, rsa_key) as client:
        r = client.post(f"/mcp/upload/{issue()}", files=files("big.xlsx", size=3 * 1024 * 1024))
    assert r.status_code == 200 and rolled == []


@respx.mock
def test_unreachable_backend_keeps_the_link_and_is_audited(settings, rsa_key, capsys):
    respx.post(f"{BASE}/api/attendance/bulk-imports").mock(side_effect=httpx.ConnectTimeout("slow"))
    with make_client(settings, rsa_key) as client:
        t = issue()
        r = client.post(f"/mcp/upload/{t}", files=files("a.xlsx"))
        assert r.status_code == 502 and r.json()["ok"] is False and "看看导入预览" in r.json()["message"]
        assert client.get(f"/mcp/upload/{t}").status_code == 200
    audit = [json.loads(l) for l in capsys.readouterr().out.splitlines() if l.startswith("{")]
    assert audit[-1]["tool"] == "upload" and audit[-1]["ok"] is False and audit[-1]["error"] == "backend unreachable"


@respx.mock
def test_chat_card_can_read_the_upload_result_across_origins(settings, rsa_key):
    # 对话里的导入卡片在宿主的沙箱域名下直接上传，读不到响应就不知道任务建没建好
    respx.post(f"{BASE}/api/attendance/bulk-imports").mock(return_value=httpx.Response(200, json={"id": "t1", "status": 0}))
    with make_client(settings, rsa_key) as client:
        t = issue()
        pre = client.options(f"/mcp/upload/{t}", headers={"Origin": "https://sandbox.example", "Access-Control-Request-Method": "POST"})
        assert pre.status_code == 204 and pre.headers["access-control-allow-origin"] == "*"
        r = client.post(f"/mcp/upload/{t}", files=files("a.xlsx"), headers={"Origin": "https://sandbox.example"})
        assert r.json()["ok"] and r.headers["access-control-allow-origin"] == "*"
        gone = client.post(f"/mcp/upload/{t}", files=files("a.xlsx"))
        assert gone.status_code == 404 and gone.headers["access-control-allow-origin"] == "*"
        assert "access-control-allow-origin" not in client.get(f"/mcp/upload/{issue()}").headers
