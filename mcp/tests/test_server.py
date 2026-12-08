import json

import httpx
import pytest
import respx
from starlette.testclient import TestClient

from hrc_mcp.auth import JwksTokenVerifier
from hrc_mcp.server import INSTRUCTIONS, build_app
from hrc_mcp.skills import skill_version


def _body(text: str) -> str:
    """去掉每条结果末尾的「进入工作台」链接，只比工具自己的话。"""
    return text.split("\n\n[进入工作台](")[0]
from hrc_mcp.tools import ToolOutcome, bulk_import, employee_period
from hrc_mcp.ui_guide import UiGuideError
from tests.conftest import FakeJwkClient

BASE = "http://host:8080"
HEADERS = {"Accept": "application/json, text/event-stream", "Content-Type": "application/json", "MCP-Protocol-Version": "2025-06-18"}


def config(*policies):
    return {"auth": {"grantedPolicies": {p: True for p in policies}}, "currentUser": {"id": "u1", "userName": "hr", "name": "HR 甲"}}


def rpc(client, token, method, params=None, id_=1, session=None):
    headers = dict(HEADERS)
    if token:
        headers["Authorization"] = f"Bearer {token}"
    if session:
        headers["Mcp-Session-Id"] = session
    body = {"jsonrpc": "2.0", "id": id_, "method": method, "params": params or {}}
    return client.post("/mcp", headers=headers, content=json.dumps(body))


def initialize(client, token, capabilities=None):
    r = rpc(client, token, "initialize", {"protocolVersion": "2025-06-18", "capabilities": capabilities or {}, "clientInfo": {"name": "t", "version": "0"}})
    assert r.status_code == 200, r.text
    session = r.headers.get("mcp-session-id")
    n = client.post("/mcp", headers={**HEADERS, "Authorization": f"Bearer {token}", **({"Mcp-Session-Id": session} if session else {})},
                    content=json.dumps({"jsonrpc": "2.0", "method": "notifications/initialized"}))
    assert n.status_code in (200, 202)
    return session


def make_client(settings, rsa_key):
    app = build_app(settings, verifier=JwksTokenVerifier(settings, jwk_client=FakeJwkClient(rsa_key.public_key())), json_response=True)
    return TestClient(app)


@respx.mock
def test_missing_token_gets_401_pointing_at_resource_metadata(settings, rsa_key, make_token):
    respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json=config()))
    with make_client(settings, rsa_key) as client:
        r = rpc(client, None, "initialize")
        assert r.status_code == 401
        assert "oauth-protected-resource" in r.headers["www-authenticate"]
        meta = client.get("/.well-known/oauth-protected-resource/mcp").json()
        assert meta["resource"] == settings.resource_url
        assert meta["authorization_servers"] == [settings.issuer + "/"] or meta["authorization_servers"] == [settings.issuer]
        assert meta["scopes_supported"] == [settings.audience, "offline_access"]
        # 令牌里没有 offline_access 照样放行：它只是请授权服务器发 refresh token，不是访问条件
        initialize(client, make_token(scope="AttendanceHost"))


def test_build_app_refuses_to_start_without_a_readable_ui_guide(settings, tmp_path):
    broken = settings.model_copy(update={"ui_guide_dir": str(tmp_path / "nope")})
    with pytest.raises(UiGuideError):
        build_app(broken)


@respx.mock
def test_tools_list_is_filtered_by_permission(settings, rsa_key, make_token):
    respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json=config("Attendance.Shifts")))
    with make_client(settings, rsa_key) as client:
        token = make_token()
        session = initialize(client, token)
        r = rpc(client, token, "tools/list", session=session, id_=2)
        assert r.status_code == 200
        # 只有班次查看权限的人也能用配置盘点读班次，其余工具都看不到
        assert [t["name"] for t in r.json()["result"]["tools"]] == ["hrc_describe_config"]

    respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json=config("Attendance.Employees")))
    with make_client(settings, rsa_key) as client:
        token = make_token(sub="another")
        session = initialize(client, token)
        tools = rpc(client, token, "tools/list", session=session, id_=2).json()["result"]["tools"]
        assert [t["name"] for t in tools] == ["hrc_find_employee", "hrc_list_unbound_accounts", "hrc_query_api", "hrc_how_to"]
        assert "不要用它" in tools[0]["description"]
        assert "outputSchema" in tools[0]


@respx.mock
def test_call_without_permission_is_a_tool_error_not_a_protocol_error(settings, rsa_key, make_token):
    respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json=config("Attendance.Shifts")))
    with make_client(settings, rsa_key) as client:
        token = make_token()
        session = initialize(client, token)
        r = rpc(client, token, "tools/call", {"name": "hrc_find_employee", "arguments": {"query": "x"}}, session=session, id_=3)
        body = r.json()
        assert "error" not in body
        assert body["result"]["isError"] is True
        assert "权限" in body["result"]["content"][0]["text"]


@respx.mock
def test_mcp_key_reaches_tools_and_is_audited(settings, rsa_key, make_token, capsys):
    keyed = settings.model_copy(update={"token_url": f"{BASE}/auth/connect/token", "mcp_client_secret": "s3cret"})
    respx.post(f"{BASE}/auth/connect/token").mock(
        return_value=httpx.Response(200, json={"access_token": make_token(mcp_key="key-1"), "token_type": "Bearer"}))
    respx.get(f"{BASE}/api/abp/application-configuration").mock(
        return_value=httpx.Response(200, json=config("Attendance.Employees")))
    respx.get(f"{BASE}/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    respx.get(f"{BASE}/api/attendance/employee-tags/by-employees").mock(return_value=httpx.Response(200, json={"items": []}))
    respx.get(f"{BASE}/api/attendance/schedules/resolve").mock(return_value=httpx.Response(204))
    key = "hrc_" + "B" * 43
    app = build_app(keyed, verifier=JwksTokenVerifier(keyed, jwk_client=FakeJwkClient(rsa_key.public_key())), json_response=True)
    with TestClient(app) as client:
        session = initialize(client, key)
        tools = rpc(client, key, "tools/list", id_=2, session=session).json()["result"]["tools"]
        assert any(t["name"] == "hrc_find_employee" for t in tools)
        rpc(client, key, "tools/call", {"name": "hrc_find_employee", "arguments": {"query": "张"}}, id_=3, session=session)

    out = capsys.readouterr().out
    audit_lines = [json.loads(line) for line in out.splitlines() if line.startswith("{")]
    assert audit_lines and audit_lines[-1]["key_id"] == "key-1"
    assert key not in out


def test_no_deletion_tool_is_ever_registered():
    import re
    from hrc_mcp.server import TOOLS
    # 删除操作永不进工具集：tools/list 只从 TOOLS 里按权限筛，这里守住源头
    deletion = re.compile(r"delete|remove|purge|erase|destroy|drop|wipe|discard|clear", re.IGNORECASE)
    names = [t.name for t in TOOLS]
    assert names, "工具集不该为空"
    assert [n for n in names if deletion.search(n)] == []


@respx.mock
def test_renamed_or_merged_tool_names_point_at_the_new_tool(settings, rsa_key, make_token):
    from hrc_mcp.server import RENAMED_TOOLS, TOOLS
    respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json=config("Attendance.Calculation")))
    registered = {t.name for t in TOOLS}
    # 旧名不再登记，指向的新名都在：不是别名，调用照样失败，只是告诉模型去用哪个
    assert not set(RENAMED_TOOLS) & registered
    assert {new for _, new, _ in RENAMED_TOOLS.values()} <= registered
    with make_client(settings, rsa_key) as client:
        token = make_token()
        session = initialize(client, token)

        def call(name, id_):
            return rpc(client, token, "tools/call", {"name": name, "arguments": {}}, session=session, id_=id_).json()["result"]
        renamed = call("hrc_analyze_employee", 3)
        merged = call("hrc_explain_metric_gap", 4)
        unknown = call("hrc_nope", 5)
    assert renamed["isError"] is True and "hrc_classify_employee_issues" in renamed["content"][0]["text"]
    assert merged["isError"] is True and "hrc_reconcile_metrics" in merged["content"][0]["text"]
    assert unknown["isError"] is True and "hrc_nope" in unknown["content"][0]["text"]


@respx.mock
def test_import_only_hr_can_preview_and_apply(settings, rsa_key, make_token):
    respx.get(f"{BASE}/api/abp/application-configuration").mock(
        return_value=httpx.Response(200, json=config("Attendance.Imports", "Attendance.Imports.Create")))
    with make_client(settings, rsa_key) as client:
        token = make_token()
        session = initialize(client, token)
        names = {t["name"] for t in rpc(client, token, "tools/list", session=session, id_=2).json()["result"]["tools"]}
    assert {"hrc_bulk_import", "hrc_preview_change", "hrc_apply_change"} <= names
    assert "hrc_recalculate" not in names


@respx.mock
def test_structured_result_carries_the_hr_text_first_and_is_audited(settings, rsa_key, make_token, capsys):
    # 有的客户端（Claude Code）只把 structuredContent 交给模型，人话必须也在里面
    respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json=config("Attendance.Employees")))
    respx.get(f"{BASE}/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    respx.get(f"{BASE}/api/attendance/employee-tags/by-employees").mock(return_value=httpx.Response(200, json={"items": []}))
    with make_client(settings, rsa_key) as client:
        token = make_token()
        session = initialize(client, token)
        tools = rpc(client, token, "tools/list", session=session, id_=2).json()["result"]["tools"]
        assert all("answer" in t["outputSchema"]["properties"] for t in tools)
        body = rpc(client, token, "tools/call", {"name": "hrc_find_employee", "arguments": {"query": "nobody"}}, session=session, id_=3).json()
        structured = body["result"]["structuredContent"]
        assert structured["answer"] == body["result"]["content"][0]["text"]
        assert next(iter(structured)) == "answer" and structured["outcome"] == "none"
        # 只读文本的客户端（Claude 桌面版）靠第二段文本拿到同一份结构化数据，人话不重复
        assert json.loads(body["result"]["content"][1]["text"]) == {k: v for k, v in structured.items() if k not in ("answer", "workbenchUrl")}
        # 每条结果结尾带主站入口；找人不涉及周期，回首页
        assert structured["workbenchUrl"].endswith("/home") and structured["answer"].endswith(f"[进入工作台]({structured['workbenchUrl']})")
    audit = [json.loads(l) for l in capsys.readouterr().out.splitlines() if l.startswith("{")]
    # 审计里的用户来自 application-configuration 的 currentUser，不是令牌里的 name：后端认的身份才是审计要记的身份
    assert audit and audit[-1]["tool"] == "hrc_find_employee" and audit[-1]["user_name"] == "HR 甲" and audit[-1]["ok"] is True


def test_instructions_are_short():
    assert 0 < len(INSTRUCTIONS) <= 500


def test_initialize_returns_instructions(settings, rsa_key, make_token):
    with make_client(settings, rsa_key) as client:
        r = rpc(client, make_token(scope="AttendanceHost"), "initialize",
                {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "t", "version": "0"}})
        got = r.json()["result"]["instructions"]
        assert got.startswith(INSTRUCTIONS) and "进入工作台" in got and got.endswith("/home.")
        assert f"current version: {skill_version()};" in got


CALENDAR_URI = "ui://hrc/calendar.html"
BULK_URI = "ui://hrc/bulk-import.html"
APPS_CAPS = {"extensions": {"io.modelcontextprotocol/ui": {"mimeTypes": ["text/html;profile=mcp-app"]}}}


@respx.mock
def test_only_the_calendar_and_bulk_import_tools_declare_a_ui(settings, rsa_key, make_token):
    respx.get(f"{BASE}/api/abp/application-configuration").mock(
        return_value=httpx.Response(200, json=config("Attendance.Periods", "Attendance.Employees", "Attendance.Shifts", "Attendance.Imports")))
    with make_client(settings, rsa_key) as client:
        token = make_token()
        session = initialize(client, token)
        tools = rpc(client, token, "tools/list", session=session, id_=2).json()["result"]["tools"]
        uris = {t["name"]: t["_meta"]["ui"]["resourceUri"] for t in tools if (t.get("_meta") or {}).get("ui")}
        assert uris == {"hrc_get_employee_period": CALENDAR_URI, "hrc_bulk_import": BULK_URI}


def test_ui_resource_is_listed_and_readable(settings, rsa_key, make_token):
    with make_client(settings, rsa_key) as client:
        token = make_token()
        session = initialize(client, token)
        listed = rpc(client, token, "resources/list", session=session, id_=2).json()["result"]["resources"]
        assert [r["uri"] for r in listed] == [CALENDAR_URI, BULK_URI]
        for n, uri in enumerate((CALENDAR_URI, BULK_URI), start=3):
            read = rpc(client, token, "resources/read", {"uri": uri}, session=session, id_=n).json()["result"]["contents"][0]
            assert read["uri"] == uri and read["mimeType"] == "text/html;profile=mcp-app"
            assert read["text"].lstrip().lower().startswith("<!doctype html>")
        # 导入卡片要直接上传文件：只有它声明可以连本服务
        csp = [r.get("_meta", {}).get("ui", {}).get("csp") for r in listed]
        assert csp == [None, {"connectDomains": [settings.resource_url.removesuffix("/mcp").rstrip("/")]}]
        unknown = rpc(client, token, "resources/read", {"uri": "ui://hrc/nope.html"}, session=session, id_=9).json()
        assert unknown["error"]["code"] == -32602


def test_initialize_declares_tools_list_changed(settings, rsa_key, make_token):
    with make_client(settings, rsa_key) as client:
        r = rpc(client, make_token(), "initialize",
                {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "t", "version": "0"}})
        caps = r.json()["result"]["capabilities"]
        assert caps["tools"]["listChanged"] is True
        assert "resources" in caps


@respx.mock
@pytest.mark.parametrize("capabilities, expected", [(APPS_CAPS, "A"), (None, "T")])
def test_app_text_is_used_only_for_clients_that_support_apps(settings, rsa_key, make_token, monkeypatch, capabilities, expected):
    respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json=config("Attendance.Periods")))

    async def fake(api, token, arguments):
        return ToolOutcome(text="T", app_text="A", structured={"outcome": "ok"})

    monkeypatch.setattr(employee_period.SPEC, "handler", fake)
    with make_client(settings, rsa_key) as client:
        token = make_token()
        session = initialize(client, token, capabilities)
        result = rpc(client, token, "tools/call", {"name": "hrc_get_employee_period", "arguments": {}}, session=session, id_=2).json()["result"]
        assert _body(result["content"][0]["text"]) == expected
        assert _body(result["structuredContent"]["answer"]) == expected


@respx.mock
def test_a_session_that_displayed_the_import_card_gets_the_short_text(settings, rsa_key, make_token, monkeypatch):
    # 实测 WorkBuddy 能显示卡片却不声明支持：卡片自己调一次工具（标记放 _meta，不放参数）后，这个会话之后都给简短版；别的会话不受影响
    # 宿主丢掉 _meta 时的退路：凭上传链接查任务只有卡片会做
    respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json=config("Attendance.Imports")))

    async def fake(api, token, arguments):
        return ToolOutcome(text="T", app_text="A", structured={"outcome": "ok"})

    monkeypatch.setattr(bulk_import.SPEC, "handler", fake)
    with make_client(settings, rsa_key) as client:
        token = make_token()
        session, other, linked = initialize(client, token), initialize(client, token), initialize(client, token)

        def call(s, args, id_):
            return _body(rpc(client, token, "tools/call", {"name": "hrc_bulk_import", "arguments": args}, session=s, id_=id_).json()["result"]["content"][0]["text"])
        assert call(session, {}, 2) == "T"
        rpc(client, token, "tools/call", {"name": "hrc_bulk_import", "arguments": {}, "_meta": {"cn.jcstack.hrc/card": True}}, session=session, id_=3)
        assert call(session, {}, 4) == "A" and call(other, {}, 5) == "T"
        call(linked, {"upload_link": "https://x/mcp/upload/t"}, 6)
        assert call(linked, {}, 7) == "A"



def test_clients_with_a_personal_key_are_recognised_by_key_not_session():
    # WorkBuddy 给卡片另开会话：按密钥认，卡片与助手的调用才对得上
    from types import SimpleNamespace
    from hrc_mcp.server import _client_key
    ctx = SimpleNamespace(request=SimpleNamespace(headers={"mcp-session-id": "s1"}))
    assert _client_key(ctx, SimpleNamespace(key_id="k1")) == "key:k1"
    assert _client_key(ctx, SimpleNamespace(key_id=None)) == "session:s1"


@respx.mock
def test_a_client_that_reads_a_card_page_gets_the_short_text(settings, rsa_key, make_token, monkeypatch):
    # 月历卡片不调工具：客户端读过卡片页面就说明它要显示卡片
    respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json=config("Attendance.Periods")))

    async def fake(api, token, arguments):
        return ToolOutcome(text="T", app_text="A", structured={"outcome": "ok"})

    monkeypatch.setattr(employee_period.SPEC, "handler", fake)
    with make_client(settings, rsa_key) as client:
        token = make_token()
        session = initialize(client, token)

        def call(id_):
            return _body(rpc(client, token, "tools/call", {"name": "hrc_get_employee_period", "arguments": {}}, session=session, id_=id_).json()["result"]["content"][0]["text"])
        assert call(2) == "T"
        rpc(client, token, "resources/read", {"uri": CALENDAR_URI}, session=session, id_=3)
        assert call(4) == "A"
