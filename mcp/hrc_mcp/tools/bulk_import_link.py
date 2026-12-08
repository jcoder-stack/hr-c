import time
from datetime import datetime, timezone

from ..auth import unverified_claims
from ..backend import BackendError, HrcApi
from ..bulk import PERIOD_CODE, period_code, status
from ..days import TENANT_TZ
from ..text import four_parts
from ..upload_store import UploadEntry, UploadStore
from . import ToolOutcome

# build_app 注入；测试直接赋值
STORE: UploadStore | None = None
RESOURCE_URL = ""
TTL_SECONDS = 1800
# 离访问令牌过期至少留这么久，HR 点开链接后还来得及传完
TOKEN_MARGIN_SECONDS = 60

INPUT_SCHEMA = {"type": "object", "properties": {"month": {"type": "string", "description": "所属月份 yyyy-MM，由 HR 说"}}, "required": ["month"]}
OUTPUT_SCHEMA = {"type": "object", "properties": {"outcome": {"type": "string"}, "month": {"type": "string"}, "uploadUrl": {"type": "string"},
                                                   "expiresAt": {"type": "string"}, "taskId": {"type": "string"}}}


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    month = str(arguments.get("month") or "").strip()
    if not PERIOD_CODE.match(month):
        return ToolOutcome("month 要写成 2026-09 这样的年月。先问 HR 导的是哪个月，不要自己猜。", {"outcome": "bad_params"}, is_error=True)
    if not RESOURCE_URL.startswith("https://"):
        return ToolOutcome("上传链接只在 https 下签发：链接本身就是一次性的写入凭证，明文传输会被截走。请管理员先给网关开 https（etc/deploy/gen-tls.sh）。",
                           {"outcome": "no_https"}, is_error=True)
    try:
        active = await api.get_active_bulk_import(token)
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}", {"outcome": "error"}, is_error=True)
    if active:
        st = status(active)
        names = "、".join(f.get("fileName") or "" for f in active.get("files") or [])
        return ToolOutcome(four_parts(f"导入 {month} 的数据", f"已经有一个没结束的批量导入，状态「{st}」，所属月份 {period_code(active.get('month')) or '未填'}，文件：{names or '无'}。",
                                      "同一时间只能有一个批量导入。", "用 hrc_bulk_import 看它；不要了就用 bulk_import_discard 先预览放弃（导入中不能放弃，等它导完）。"),
                           {"outcome": "active_task", "taskId": active.get("id")})

    claims = unverified_claims(token)
    expires_at = min(time.time() + TTL_SECONDS, float(claims["exp"]) - TOKEN_MARGIN_SECONDS)
    if expires_at <= time.time() + TOKEN_MARGIN_SECONDS:
        return ToolOutcome("你的登录一分钟内就要过期，签出的链接会立刻失效。请在客户端里重新连接 HR.C（或稍等客户端自动续期）后再要链接。",
                           {"outcome": "token_expiring"}, is_error=True)
    assert STORE is not None  # build_app 未注入就调用是接线错误
    entry = UploadEntry(str(claims["sub"]), str(claims.get("name") or claims.get("preferred_username") or claims["sub"]),
                        str(claims["mcp_key"]) if claims.get("mcp_key") else None, token, month, expires_at)
    link = f"{RESOURCE_URL.rstrip('/')}/upload/{STORE.issue(entry)}"
    deadline = datetime.fromtimestamp(expires_at, TENANT_TZ).strftime("%m-%d %H:%M")
    basis = f"文件经这个链接直接交给 HR.C 的批量导入，不进对话；系统按 sheet 认种类，花名册会先试运行，不会直接写库。默认只重算 {month} 这一期，预览时可以改。"
    structured = {"outcome": "issued", "month": month, "uploadUrl": link, "expiresAt": datetime.fromtimestamp(expires_at, timezone.utc).isoformat()}
    return ToolOutcome(
        # 回复写在卡片显示之前，认不出客户端显示不显示卡片：一种写法两边都能用，链接始终给
        four_parts(f"导入 {month} 的数据", f"把文件拖进对话里的上传卡片；没有卡片就用这个链接在浏览器里传（{deadline} 前有效）：{link}", basis,
                   "只回一两句话：请 HR 用卡片或链接上传，附上链接，不要复述上传说明。在卡片里传好后卡片自动显示预览，HR 可以直接点「开始导入」；"
                   "用浏览器传的，HR 说传好了再用 hrc_bulk_import（带 wait_seconds=50）读预览。"),
        structured)
