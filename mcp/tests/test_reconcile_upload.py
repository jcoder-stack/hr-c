import time
from pathlib import Path

import jwt

from hrc_mcp import server
from hrc_mcp.reconcile_uploads import ReconcileLink, ReconcileUploadStore
from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import reconcile_link
from tests.reconcile_fixtures import csv_bytes, xlsx_bytes
from tests.test_server import make_client

XLSX = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"


def tok(exp_in=3600, **extra):
    return jwt.encode({"sub": "u1", "name": "HR 甲", "exp": int(time.time()) + exp_in, **extra}, "k" * 32, algorithm="HS256")


def setup(resource="https://hr.example/mcp"):
    reconcile_link.STORE = ReconcileUploadStore()
    reconcile_link.RESOURCE_URL = resource
    reconcile_link.TTL_SECONDS = 1800


async def test_issues_a_link_and_an_upload_id():
    setup()
    out = await reconcile_link.run(HrcApi("http://x"), tok(mcp_key="key-1"), {"period": "2026-09"})
    url = out.structured["uploadUrl"]
    assert url.startswith("https://hr.example/mcp/reconcile-upload/") and url in out.text
    link = reconcile_link.STORE.link(url.rsplit("/", 1)[1])
    assert link.period == "2026-09" and link.user_id == "u1" and link.key_id == "key-1"
    assert link.upload_id == out.structured["uploadId"] and out.structured["expiresAt"]


async def test_link_never_outlives_the_access_token():
    setup()
    token = tok(exp_in=300)
    out = await reconcile_link.run(HrcApi("http://x"), token, {"period": "2026-09"})
    link = reconcile_link.STORE.link(out.structured["uploadUrl"].rsplit("/", 1)[1])
    assert link.expires_at <= jwt.decode(token, options={"verify_signature": False})["exp"] - 60


async def test_refuses_without_https_and_with_a_bad_period_and_a_dying_token():
    setup("http://hr.example/mcp")
    assert (await reconcile_link.run(HrcApi("http://x"), tok(), {"period": "2026-09"})).structured["outcome"] == "no_https"
    setup()
    assert (await reconcile_link.run(HrcApi("http://x"), tok(), {"period": "9月"})).structured["outcome"] == "bad_params"
    assert (await reconcile_link.run(HrcApi("http://x"), tok(exp_in=90), {"period": "2026-09"})).structured["outcome"] == "token_expiring"


def test_store_drops_expired_links_and_their_uploads():
    now = [1000.0]
    store = ReconcileUploadStore(clock=lambda: now[0])
    token, upload_id = store.issue(ReconcileLink("u1", "甲", None, "2026-09", 1100.0))
    from hrc_mcp.reconcile_sheet import read_report
    store.put(token, read_report("a.csv", csv_bytes()))
    assert store.upload(upload_id) is not None
    now[0] = 1100.0
    assert store.link(token) is None and store.upload(upload_id) is None


def issue(period="2026-09"):
    return server.RECONCILE_UPLOADS.issue(ReconcileLink("u1", "HR 甲", "key-1", period, time.time() + 600))


def test_page_shows_period_is_not_used_up_and_an_expired_link_says_expired(settings, rsa_key):
    with make_client(settings, rsa_key) as client:
        token, _ = issue()
        assert "2026-09" in client.get(f"/mcp/reconcile-upload/{token}").text
        assert client.get(f"/mcp/reconcile-upload/{token}").status_code == 200
        page = client.get("/mcp/reconcile-upload/nope")
        assert page.status_code == 404 and "链接已失效" in page.text and "已用过" not in page.text


def test_upload_reports_people_and_columns_and_keeps_only_parsed_rows(settings, rsa_key, tmp_path, monkeypatch):
    monkeypatch.setenv("TMPDIR", str(tmp_path))
    with make_client(settings, rsa_key) as client:
        token, upload_id = issue()
        r = client.post(f"/mcp/reconcile-upload/{token}", files={"file": ("9月.xlsx", xlsx_bytes(), XLSX)})
        body = r.json()
        assert r.status_code == 200 and body["ok"] and body["people"] == 2
        assert body["compared"][:2] == ["应出勤天数", "实际出勤天数"] and body["unknown"] == ["新奇指标"] and body["notCompared"] == 3
        stored = server.RECONCILE_UPLOADS.upload(upload_id)
        assert [p.account for p in stored.people] == ["账号甲", "账号乙"]
        assert stored.user_id == "u1" and not hasattr(stored, "access_token") and stored.period == "2026-09"
        assert not hasattr(stored, "content") and not any(isinstance(v, (bytes, bytearray)) for v in vars(stored).values())
        # 换一个文件在同一个链接上重传，覆盖上一份
        r2 = client.post(f"/mcp/reconcile-upload/{token}", files={"file": ("9月.csv", csv_bytes(), "text/csv")})
        assert r2.json()["people"] == 2 and server.RECONCILE_UPLOADS.upload(upload_id).header[3] == "部门"
    assert list(Path(tmp_path).iterdir()) == []


def test_malformed_upload_requests_are_4xx(settings, rsa_key):
    with make_client(settings, rsa_key) as client:
        token, _ = issue()
        assert client.post(f"/mcp/reconcile-upload/{token}", files={"other": ("a.csv", b"x", "text/csv")}).status_code == 400
        assert client.post("/mcp/reconcile-upload/nope", files={"file": ("a.csv", b"x", "text/csv")}).status_code == 404
        two = [("file", ("a.csv", csv_bytes(), "text/csv")), ("file", ("b.csv", csv_bytes(), "text/csv"))]
        assert client.post(f"/mcp/reconcile-upload/{token}", files=two).status_code == 400
        bad_length = {"content-length": "abc", "content-type": "multipart/form-data; boundary=b"}
        assert client.post(f"/mcp/reconcile-upload/{token}", content=b"x", headers=bad_length).status_code == 400


def test_early_413_discards_the_previously_stored_sheet(settings, rsa_key, monkeypatch):
    from hrc_mcp.upload import InMemoryMultiPartParser
    with make_client(settings, rsa_key) as client:
        token, upload_id = issue()
        assert client.post(f"/mcp/reconcile-upload/{token}", files={"file": ("9月.csv", csv_bytes(), "text/csv")}).status_code == 200
        monkeypatch.setattr(InMemoryMultiPartParser, "spool_max_size", 100)
        assert client.post(f"/mcp/reconcile-upload/{token}", files={"file": ("9月.csv", csv_bytes(), "text/csv")}).status_code == 413
        assert server.RECONCILE_UPLOADS.upload(upload_id) is None


def _broken_xlsx() -> bytes:
    import io, zipfile
    out = io.BytesIO()
    with zipfile.ZipFile(out, "w") as z:
        z.writestr("[Content_Types].xml", "<broken")
        z.writestr("xl/workbook.xml", "<broken")
    return out.getvalue()


def test_broken_workbook_is_a_422_discards_the_previous_sheet_and_audits(settings, rsa_key, capsys):
    with make_client(settings, rsa_key) as client:
        token, upload_id = issue()
        assert client.post(f"/mcp/reconcile-upload/{token}", files={"file": ("9月.csv", csv_bytes(), "text/csv")}).status_code == 200
        assert server.RECONCILE_UPLOADS.upload(upload_id) is not None
        assert client.post(f"/mcp/reconcile-upload/{token}", files={"file": ("a.xlsx", b"junk", XLSX)}).status_code == 422
        assert server.RECONCILE_UPLOADS.upload(upload_id) is None
        assert client.post(f"/mcp/reconcile-upload/{token}", files={"file": ("9月.csv", csv_bytes(), "text/csv")}).status_code == 200
        r = client.post(f"/mcp/reconcile-upload/{token}", files={"file": ("a.xlsx", _broken_xlsx(), XLSX)})
        assert r.status_code == 422 and "xlsx" in r.json()["message"] and "ParseError" not in r.json()["message"]
        assert server.RECONCILE_UPLOADS.upload(upload_id) is None
        assert '"ok": false' in capsys.readouterr().out
