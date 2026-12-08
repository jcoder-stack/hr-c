import time
from datetime import datetime, timezone

from ..auth import unverified_claims
from ..backend import HrcApi
from ..bulk import PERIOD_CODE
from ..days import TENANT_TZ
from ..reconcile_uploads import ReconcileLink, ReconcileUploadStore
from ..text import four_parts
from . import ToolOutcome, ToolSpec

# build_app 注入；测试直接赋值
STORE: ReconcileUploadStore | None = None
RESOURCE_URL = ""
TTL_SECONDS = 1800
# 离访问令牌过期至少留这么久，HR 点开链接后还来得及传完
TOKEN_MARGIN_SECONDS = 60

DESCRIPTION = (
    "整张企微月报要全员对账时的第一步：给 HR 一个上传链接（到期前可以重传，重传会替换上一份），HR 在浏览器里把企微导出的月报（xlsx 或 csv，一次一个文件）传上来，"
    "文件本身只在 HR.C 服务的内存里，不进对话、不入库、不落盘，比对完即删；只有比对结果（含人名、账号）会进对话。period 必填：先问 HR 对的是哪个周期，不要自己猜。"
    "整张企微月报全员对账首选这条路：HR 说传好了，按页面写的人数与列确认，再调 hrc_reconcile_metrics，把 upload 填成这里返回的 uploadId，一次比完；"
    "只有浏览器上传用不了时，才退回 hrc_reconcile_metrics 的 people 分批。"
    "只问一个人的一两个数字时不要用它，用 hrc_reconcile_metrics 的单个数字写法或 rows。"
)
INPUT_SCHEMA = {"type": "object", "properties": {"period": {"type": "string", "description": "周期编码，如 2026-09，由 HR 说"}}, "required": ["period"]}
OUTPUT_SCHEMA = {"type": "object", "properties": {"outcome": {"type": "string"}, "period": {"type": "string"}, "uploadUrl": {"type": "string"},
                                                   "expiresAt": {"type": "string"}, "uploadId": {"type": "string"}}}


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    period = str(arguments.get("period") or "").strip()
    if not PERIOD_CODE.match(period):
        return ToolOutcome("period 要写成 2026-09 这样的年月。先问 HR 对的是哪个周期，不要自己猜。", {"outcome": "bad_params"}, is_error=True)
    if not RESOURCE_URL.startswith("https://"):
        return ToolOutcome("上传链接只在 https 下签发：链接本身就是上传凭证，明文传输会被截走。请管理员先给网关开 https（etc/deploy/gen-tls.sh）。",
                           {"outcome": "no_https"}, is_error=True)
    claims = unverified_claims(token)
    expires_at = min(time.time() + TTL_SECONDS, float(claims["exp"]) - TOKEN_MARGIN_SECONDS)
    if expires_at <= time.time() + TOKEN_MARGIN_SECONDS:
        return ToolOutcome("你的登录一分钟内就要过期，签出的链接会立刻失效。请在客户端里重新连接 HR.C（或稍等客户端自动续期）后再要链接。",
                           {"outcome": "token_expiring"}, is_error=True)
    assert STORE is not None  # build_app 未注入就调用是接线错误
    link = ReconcileLink(str(claims["sub"]), str(claims.get("name") or claims.get("preferred_username") or claims["sub"]),
                         str(claims["mcp_key"]) if claims.get("mcp_key") else None, period, expires_at)
    url_token, upload_id = STORE.issue(link)
    url = f"{RESOURCE_URL.rstrip('/')}/reconcile-upload/{url_token}"
    deadline = datetime.fromtimestamp(expires_at, TENANT_TZ).strftime("%m-%d %H:%M")
    return ToolOutcome(
        four_parts(f"对账 {period} 的企微月报", f"上传链接 {deadline} 前有效：{url}",
                   "月报文件本身只在 HR.C 服务的内存里读，不进对话、不入库、不落盘，比对完就删，只有比对结果进对话；到期前可以重传，重传会替换上一份；页面收到后会先写出认出几人、会比哪些列、哪些列认不出。",
                   f"请 HR 点开链接上传企微月报；传好后告诉我，我按页面写的人数与列确认，再用 hrc_reconcile_metrics 的 upload（{upload_id}）一次比完。"),
        {"outcome": "issued", "period": period, "uploadUrl": url, "uploadId": upload_id,
         "expiresAt": datetime.fromtimestamp(expires_at, timezone.utc).isoformat()})


SPEC = ToolSpec(name="hrc_reconcile_link", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Periods", handler=run)
