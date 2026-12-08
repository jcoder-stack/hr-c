import httpx
import respx

from hrc_mcp import server
from hrc_mcp.download_store import DownloadEntry
from tests.test_server import BASE, make_client

XLSX = b"PK\x03\x04fake"


@respx.mock
def test_download_streams_backend_file_once(settings, rsa_key):
    respx.get(f"{BASE}/api/attendance/periods/2026-08/export").mock(return_value=httpx.Response(
        200, content=XLSX, headers={"content-type": "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                                    "content-disposition": "attachment; filename=attendance-2026-08.xlsx; filename*=UTF-8''attendance-2026-08.xlsx"}))
    with make_client(settings, rsa_key) as client:
        token = server.DOWNLOADS.issue(DownloadEntry("u1", "monthly", "/api/attendance/periods/2026-08/export", [("Format", "xlsx")], "hr-token", 0.0))
        r = client.get(f"/mcp/download/{token}")
        assert r.status_code == 200 and r.content == XLSX
        assert r.headers["content-type"].startswith("application/vnd.openxmlformats")
        assert "attendance-2026-08.xlsx" in r.headers["content-disposition"]
        assert respx.calls.last.request.headers["authorization"] == "Bearer hr-token"
        again = client.get(f"/mcp/download/{token}")
        assert again.status_code == 404 and "重新导出" in again.text and "重新预览" not in again.text
        unknown = client.get("/mcp/download/nope")
        assert unknown.status_code == 404 and "已失效" in unknown.text


@respx.mock
def test_expired_login_is_told_plainly(settings, rsa_key):
    respx.get(f"{BASE}/api/attendance/periods/2026-08/issues/export").mock(return_value=httpx.Response(401))
    with make_client(settings, rsa_key) as client:
        token = server.DOWNLOADS.issue(DownloadEntry("u1", "issues", "/api/attendance/periods/2026-08/issues/export", [], "old", 0.0))
        r = client.get(f"/mcp/download/{token}")
        assert r.status_code == 401 and "登录已过期" in r.text


def _generated_entry():
    return DownloadEntry(None, "schedule_override_rows", "", [], "", 0.0, content=XLSX, filename="例外排班预览-2026-09-27.xlsx",
                         media_type="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")


def test_used_or_expired_preview_file_says_to_preview_again(settings, rsa_key, monkeypatch):
    import hrc_mcp.download_store as ds
    with make_client(settings, rsa_key) as client:
        token = server.DOWNLOADS.issue(_generated_entry())
        assert client.get(f"/mcp/download/{token}").content == XLSX
        again = client.get(f"/mcp/download/{token}")
        assert again.status_code == 404 and "重新预览" in again.text and "重新导出" not in again.text

        token = server.DOWNLOADS.issue(_generated_entry())
        real_monotonic = ds.time.monotonic
        monkeypatch.setattr(ds.time, "monotonic", lambda: real_monotonic() + 601)
        r = client.get(f"/mcp/download/{token}")
        assert r.status_code == 404 and "重新预览" in r.text and "重新导出" not in r.text
