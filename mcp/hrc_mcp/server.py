import json
import time
from urllib.parse import urlsplit
from pathlib import Path
from typing import Any

import uvicorn
from mcp import types
from mcp.server.auth.middleware.auth_context import get_access_token
from mcp.server.auth.provider import TokenVerifier
from mcp.server.auth.routes import create_protected_resource_routes
from mcp.server.auth.settings import AuthSettings
from mcp.server.apps import client_supports_apps
from mcp.server.lowlevel import Server
from mcp.server.lowlevel.server import NotificationOptions
from mcp.shared.exceptions import MCPError

from . import audit
from .apps import APP_MIME, BULK_URI, PAGES
from .mcp_keys import CompositeTokenVerifier, McpKeyExchanger
from .auth import JwksTokenVerifier, unverified_claims
from .backend import HrcApi
from .bulk import site_url
from .links import HOME, link_line, workbench_path
from .download import make_download_route
from .download_store import DownloadStore
from .skill_download import make_skill_route
from .skills import skill_version
from .knowledge import AnomalyCauses, KnowledgeBase
from .permission_names import display
from .permissions import PermissionCache
from .preview_store import PreviewStore
from .schema import portable
from .settings import Settings
from .tools import ToolSpec
from .tools import (anomaly_causes, anomaly_history, anomaly_landscape, apply_change, bulk_import, bulk_import_link, classify_employee_issues, describe_config, employee_evidence, employee_period, explain_day, explain_metric_gap, export, find_employee,
                    get_bulk_import, how_to, list_unbound_accounts, period_issues, period_status, preview_change, query_api, recalculate, setup_issues, staff_changes, todos,
                    employee_records, day_roster, reconcile_metrics, reconcile_link, punches, adjusted_requests, pending_requests)
from .ui_guide import UiGuide
from .reconcile_uploads import ReconcileUploadStore
from .upload import make_reconcile_routes, make_upload_routes
from .upload_store import UploadStore

TOOLS: list[ToolSpec] = [todos.SPEC, staff_changes.SPEC, employee_records.SPEC, day_roster.SPEC, find_employee.SPEC, list_unbound_accounts.SPEC, period_status.SPEC, setup_issues.SPEC, describe_config.SPEC, preview_change.SPEC, apply_change.SPEC,
                         recalculate.SPEC, employee_period.SPEC, explain_day.SPEC, period_issues.SPEC, classify_employee_issues.SPEC,
                         reconcile_link.SPEC, reconcile_metrics.SPEC, export.SPEC, query_api.SPEC, how_to.SPEC,
                         bulk_import.SPEC, anomaly_causes.SPEC, anomaly_landscape.SPEC, employee_evidence.SPEC, anomaly_history.SPEC, punches.SPEC, adjusted_requests.SPEC, pending_requests.SPEC]

# 改过名或并入别的工具的旧名 → （改名为 / 并入，新工具，怎么用）。缓存了旧工具列表的客户端还会按旧名调；
# 不是别名，调用照样失败，只告诉模型去用哪个
RENAMED_TOOLS: dict[str, tuple[str, str, str]] = {
    "hrc_analyze_employee": ("改名为", "hrc_classify_employee_issues", ""),
    "hrc_explain_metric_gap": ("并入", "hrc_reconcile_metrics", "（单个数字的写法）"),
    "hrc_bulk_import_link": ("并入", "hrc_bulk_import", ""),
    "hrc_get_bulk_import": ("并入", "hrc_bulk_import", ""),
    "hrc_summarize_period": ("并入", "hrc_recalculate", "（带 summarize_only=true）"),
    "hrc_get_employee_calendar": ("并入", "hrc_get_employee_period", "（带 table=true）"),
}


def _unknown_tool(name: str) -> str:
    if name in RENAMED_TOOLS:
        verb, new, how = RENAMED_TOOLS[name]
        return f"工具 {name} 已{verb} {new}，请重新获取工具列表后用 {new}{how}。"
    return f"没有叫 {name} 的工具。"


# 每次 build_app 会重新赋值；测试与导出类工具通过模块属性拿到当前进程的下载令牌 store
DOWNLOADS = DownloadStore()
UPLOADS = UploadStore()
RECONCILE_UPLOADS = ReconcileUploadStore()

INSTRUCTIONS = (Path(__file__).parent / "instructions.md").read_text(encoding="utf-8").strip()


def instructions(site: str) -> str:
    """说明里带上技能当前版本，模型能比对已装技能是否过期；再带上主站首页，这一轮没调工具的回复也能给出「进入工作台」链接。"""
    return (INSTRUCTIONS + f"\nSkill hr-c-assistant current version: {skill_version()}; if it is missing or the loaded skill shows another version, "
            "use hrc_how_to topic 安装技能."
            + f"\nEnd every reply with the 「进入工作台」 link from the latest tool result, as given; if no tool ran this turn, link {site}{HOME}.")


# 能显示卡片的客户端：读过卡片页面，或卡片自己调过工具。有的客户端（实测 WorkBuddy）能显示卡片却不在握手里声明支持，
# 声明支持的也不一定真显示，所以这两个信号比声明更可靠；三者有一个就给简短的界面版人话。
# WorkBuddy 给卡片另开一条 MCP 会话，按会话认不出来：用个人密钥连的按「用户 + 密钥」记，否则按会话编号记。
# WorkBuddy 在工具调用之后才读卡片页面，所以每个客户端第一次仍是全文；密钥对应的客户端不会变，记得久一些。
# 技术参数：密钥记 30 天，会话记 12 小时；只在进程内记，重启后从头认
_CARD_SESSIONS: dict[str, float] = {}
CARD_KEY_SECONDS = 30 * 24 * 3600
CARD_SESSION_SECONDS = 12 * 3600


def _mark_card(client_key: str) -> None:
    _CARD_SESSIONS[client_key] = time.time() + (CARD_KEY_SECONDS if client_key.startswith("key:") else CARD_SESSION_SECONDS)


def _client_key(ctx, token) -> str | None:
    key_id = getattr(token, "key_id", None)
    if key_id:
        return f"key:{key_id}"
    request = getattr(ctx, "request", None)
    sid = request.headers.get("mcp-session-id") if request is not None else None
    return f"session:{sid}" if sid else None


CARD_META = "cn.jcstack.hrc/card"


def _from_card(ctx, arguments: dict) -> bool:
    """卡片发出的调用：_meta 带卡片标记（宿主可能丢掉），或凭上传链接查任务（只有卡片这么查）。"""
    meta = getattr(ctx, "meta", None)
    data = meta.model_dump(by_alias=True) if hasattr(meta, "model_dump") else (meta or {})
    return data.get(CARD_META) is True or bool(arguments.get("upload_link"))


def _card_seen(key: str | None) -> bool:
    now = time.time()
    for k in [k for k, t in _CARD_SESSIONS.items() if t <= now]:
        del _CARD_SESSIONS[k]
    return key is not None and key in _CARD_SESSIONS


def _visible(spec: ToolSpec, granted: set[str]) -> bool:
    return spec.permission in granted or any(p in granted for p in spec.any_of)


# 有的客户端（实测 Claude Code）只把 structuredContent 交给模型、丢掉文本内容；人话是承重的那份，所以结构化结果里也放一份，排在最前
WORKBENCH_SCHEMA = {"type": "string", "description": "主站上与这次结果最相关的页面地址，回复结尾以「进入工作台」链接原样带上"}
ANSWER_SCHEMA = {"type": "string", "description": "给 HR 的完整说明（回显、结论、依据、下一步），先读这一段，再看其余字段"}


def _tool(spec: ToolSpec) -> types.Tool:
    output = {**spec.output_schema, "properties": {"answer": ANSWER_SCHEMA, **spec.output_schema.get("properties", {}), "workbenchUrl": WORKBENCH_SCHEMA}}
    meta = {"ui": {"resourceUri": spec.ui_uri}} if spec.ui_uri else None
    return types.Tool(name=spec.name, description=spec.description, inputSchema=portable(spec.input_schema), outputSchema=portable(output), _meta=meta)


class _HrcServer(Server):
    # SDK 的 streamable HTTP runner 调 create_initialization_options() 不带参数，listChanged 只能在这里补
    def create_initialization_options(self, notification_options=None, *args, **kwargs):
        return super().create_initialization_options(notification_options or NotificationOptions(tools_changed=True), *args, **kwargs)


def _error(text: str) -> types.CallToolResult:
    return types.CallToolResult(content=[types.TextContent(type="text", text=text)], isError=True)


def build_app(settings: Settings, verifier: TokenVerifier | None = None, api: HrcApi | None = None, json_response: bool = False):
    global DOWNLOADS, UPLOADS, RECONCILE_UPLOADS
    # 装不到知识库 / 操作手册就不该起服务：KnowledgeError / UiGuideError 不捕获，让进程直接失败
    kb = KnowledgeBase.load(settings.knowledge_dir)
    explain_metric_gap.KNOWLEDGE = kb
    anomaly_landscape.KNOWLEDGE = kb
    employee_evidence.KNOWLEDGE = kb
    anomaly_causes.CAUSES = AnomalyCauses.load(settings.knowledge_dir)
    how_to.GUIDE = UiGuide.load(settings.ui_guide_dir)
    how_to.RESOURCE_URL = settings.resource_url
    api = api or HrcApi(settings.api_base, verify=not settings.api_insecure)
    permissions = PermissionCache(api, settings.permission_cache_seconds)
    by_name = {t.name: t for t in TOOLS}
    store = PreviewStore()
    preview_change.STORE = store
    apply_change.STORE = store
    DOWNLOADS = DownloadStore()
    UPLOADS = UploadStore()
    RECONCILE_UPLOADS = ReconcileUploadStore()
    export.STORE = DOWNLOADS
    export.RESOURCE_URL = settings.resource_url
    bulk_import_link.STORE = UPLOADS
    bulk_import_link.RESOURCE_URL = settings.resource_url
    bulk_import_link.TTL_SECONDS = settings.upload_link_seconds
    get_bulk_import.RESOURCE_URL = settings.resource_url
    get_bulk_import.UPLOADS = UPLOADS
    reconcile_link.STORE = RECONCILE_UPLOADS
    reconcile_link.RESOURCE_URL = settings.resource_url
    reconcile_link.TTL_SECONDS = settings.upload_link_seconds

    async def on_list_tools(ctx, params) -> types.ListToolsResult:
        token = get_access_token()
        # 只有查看权限的人根本看不到写工具：模型看不见就不会反复试
        granted = await permissions.granted(token.token) if token else set()
        return types.ListToolsResult(tools=[_tool(t) for t in TOOLS if _visible(t, granted)])

    async def on_call_tool(ctx, params) -> types.CallToolResult:
        token = get_access_token()
        spec = by_name.get(params.name)
        if spec is None:
            return _error(_unknown_tool(params.name))
        if token is None:
            return _error("令牌无效或已过期，请重新登录。")
        granted = await permissions.granted(token.token)
        user = await permissions.current_user(token.token)
        if not _visible(spec, granted):
            return _error(f"你的账号没有『{display(spec.permission)}』权限，请找管理员。")

        arguments: dict[str, Any] = params.arguments or {}
        client_key = _client_key(ctx, token)
        if _from_card(ctx, arguments) and client_key:
            _mark_card(client_key)
        started = time.monotonic()
        try:
            outcome = await spec.handler(api, token.token, arguments)
        except Exception as err:  # 业务失败必须变成工具结果而不是协议错误，模型才读得到细节
            audit.log(user, spec.name, arguments, ok=False, elapsed_ms=int((time.monotonic() - started) * 1000), error=str(err),
                      key_id=getattr(token, "key_id", None))
            return _error(f"工具执行失败：{err}")
        audit.log(user, spec.name, arguments, ok=not outcome.is_error, elapsed_ms=int((time.monotonic() - started) * 1000),
                  error=outcome.text if outcome.is_error else None, key_id=getattr(token, "key_id", None))
        text = outcome.app_text if outcome.app_text and (client_supports_apps(ctx) or _card_seen(client_key)) else outcome.text
        # 每条结果都带回主站的入口，HR 要自己去网页上看或操作时一点即到
        workbench = site + workbench_path(spec.name, arguments, outcome.structured)
        text += link_line(workbench)
        content = [types.TextContent(type="text", text=text)]
        if outcome.structured and not outcome.is_error:
            # 另有客户端（实测 Claude 桌面版）只把文本内容交给模型、看不到 structuredContent；按 MCP 规范把结构化结果序列化成第二段文本，
            # 人话已在第一段，不重复放 answer
            content.append(types.TextContent(type="text", text=json.dumps(outcome.structured, ensure_ascii=False, separators=(",", ":"))))
        return types.CallToolResult(
            content=content,
            structuredContent={"answer": text, **outcome.structured, "workbenchUrl": workbench} if outcome.structured else None,
            isError=outcome.is_error,
        )

    def page_meta(uri: str) -> dict | None:
        # 导入卡片要把文件直接传到本服务的上传地址，宿主按这里声明的域名放行卡片联网
        return {"ui": {"csp": {"connectDomains": [origin(settings.resource_url)]}}} if uri == BULK_URI else None

    async def on_list_resources(ctx, params) -> types.ListResourcesResult:
        return types.ListResourcesResult(resources=[types.Resource(name=name, uri=uri, mimeType=APP_MIME, _meta=page_meta(uri)) for uri, (name, _) in PAGES.items()])

    async def on_read_resource(ctx, params) -> types.ReadResourceResult:
        page = PAGES.get(str(params.uri))
        if page is None:
            raise MCPError(types.INVALID_PARAMS, f"找不到资源 {params.uri}")
        token = get_access_token()
        # 只有要显示卡片的客户端才读卡片页面（不支持界面的从来不读）：记下它，月历这种不调工具的卡片也能认出来
        client_key = _client_key(ctx, token)
        if client_key:
            _mark_card(client_key)
        if token is not None:
            # 读页面不调后端：用户取自已验过签的令牌；审计写不了也不能挡住页面
            try:
                claims = unverified_claims(token.token)
            except Exception:
                claims = {}
            audit.log({"id": claims.get("sub"), "name": claims.get("name") or claims.get("preferred_username")}, "resources/read",
                      {"uri": str(params.uri)}, ok=True, elapsed_ms=0, key_id=getattr(token, "key_id", None))
        return types.ReadResourceResult(contents=[types.TextResourceContents(uri=str(params.uri), mimeType=APP_MIME, text=page[1], _meta=page_meta(str(params.uri)))])

    site = site_url(settings.resource_url)
    server = _HrcServer("hr-c", instructions=instructions(site), on_list_tools=on_list_tools, on_call_tool=on_call_tool,
                        on_list_resources=on_list_resources, on_read_resource=on_read_resource)
    auth = AuthSettings(
        issuer_url=settings.issuer,
        resource_server_url=settings.resource_url,
        required_scopes=[settings.audience],
        validate_token_resource=settings.validate_token_resource,
    )
    jwt_verifier = verifier or JwksTokenVerifier(settings)
    exchanger = McpKeyExchanger(settings, jwt_verifier) if settings.mcp_client_secret else None
    # SDK 只在 host 落在回环地址时才自动开启 DNS-rebinding 的 Host 头校验；
    # 本服务实际监听 0.0.0.0、经反向代理转发，Host 头是外部域名/IP，传回环值反而会把生产流量也拦掉
    app = server.streamable_http_app(
        token_verifier=CompositeTokenVerifier(jwt_verifier, exchanger), auth=auth, json_response=json_response, host="0.0.0.0",
        custom_starlette_routes=[make_download_route(DOWNLOADS, api), make_skill_route(), *make_upload_routes(UPLOADS, api, site_url(settings.resource_url)), *make_reconcile_routes(RECONCILE_UPLOADS)],
    )
    _advertise_offline_access(app, auth)
    return app


def origin(url: str) -> str:
    parts = urlsplit(url)
    return f"{parts.scheme}://{parts.netloc}"


def _advertise_offline_access(app, auth: AuthSettings) -> None:
    """资源元数据的 scopes_supported 加上 offline_access。

    SDK 直接拿 required_scopes 当 scopes_supported，而 required_scopes 同时用来校验令牌，不能往里加。
    很多客户端只按这份列表申请 scope，缺了 offline_access 就拿不到 refresh token，令牌一过期就要重新授权。
    """
    replacement = create_protected_resource_routes(
        resource_url=auth.resource_server_url,
        authorization_servers=[auth.issuer_url],
        scopes_supported=[*(auth.required_scopes or []), "offline_access"],
    )[0]
    for i, route in enumerate(app.router.routes):
        if getattr(route, "path", None) == replacement.path:
            app.router.routes[i] = replacement
            return
    raise RuntimeError(f"没找到资源元数据路由 {replacement.path}，SDK 的路由结构变了")


def main() -> None:
    settings = Settings()
    uvicorn.run(build_app(settings), host="0.0.0.0", port=settings.port)
