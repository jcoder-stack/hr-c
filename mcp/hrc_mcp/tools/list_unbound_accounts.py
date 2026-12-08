from ..backend import BackendError, HrcApi
from ..labels import label, reverse
from ..text import four_parts
from . import ToolOutcome, ToolSpec

# 一次对话里列太多 HR 也看不完，取不全时明说
MAX = 100
STATUSES = ["待处理", "已忽略", "已绑定", "全部"]

DESCRIPTION = (
    "列出导入企微导出时没能按姓名自动绑定到员工的账号：见过的名字、没绑上的原因、首末次出现日期、"
    "被暂存的行数与来源文件。默认只列待处理，也可看已忽略、已绑定或全部。"
    "不要用它找员工——按姓名或账号找人用 hrc_find_employee；不要用它做绑定——绑定、忽略要用 hrc_preview_change 的 account_bind、account_ignore 先预览。"
)
INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "status": {"type": "string", "enum": STATUSES, "default": "待处理", "description": "账号状态，默认待处理；全部 = 不按状态过滤"},
        "filter": {"type": "string", "description": "账号或姓名片段，可空"},
    },
}
BATCH_SCHEMA = {"type": "object", "properties": {"fileName": {"type": "string"}, "kind": {"type": "string"}, "rowCount": {"type": "integer"}}}
ACCOUNT_SCHEMA = {
    "type": "object",
    "properties": {
        "account": {"type": "string"},
        "seenNames": {"type": "array", "items": {"type": "string"}},
        "reason": {"type": "string"},
        "status": {"type": "string"},
        "firstSeen": {"type": ["string", "null"]},
        "lastSeen": {"type": ["string", "null"]},
        "pendingRowCount": {"type": "integer"},
        "boundEmployeeName": {"type": ["string", "null"]},
        "batches": {"type": "array", "items": BATCH_SCHEMA},
    },
}
OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "status": {"type": "string"},
        "filter": {"type": "string"},
        "totalCount": {"type": "integer"},
        "returned": {"type": "integer"},
        "accounts": {"type": "array", "items": ACCOUNT_SCHEMA},
        "outcome": {"type": "string", "enum": ["found", "none"]},
    },
    "required": ["status", "filter", "totalCount", "returned", "accounts", "outcome"],
}


def _view(item: dict) -> dict:
    return {
        "account": item.get("account"),
        "seenNames": item.get("seenNames") or [],
        "reason": label("unbound_reason", item.get("reason")),
        "status": label("unbound_status", item.get("status")),
        "firstSeen": item.get("firstSeen"),
        "lastSeen": item.get("lastSeen"),
        "pendingRowCount": item.get("pendingRowCount") or 0,
        "boundEmployeeName": item.get("boundEmployeeName"),
        "batches": [{"fileName": b.get("fileName"), "kind": label("import_kind", b.get("kind")), "rowCount": b.get("rowCount") or 0}
                    for b in item.get("batches") or []],
    }


def _line(a: dict) -> str:
    names = "、".join(a["seenNames"]) or "无"
    text = f"{a['account']}：见过的名字 {names}；{a['reason']}；{a['firstSeen'] or '?'}～{a['lastSeen'] or '?'}；暂存 {a['pendingRowCount']} 行"
    if a["batches"]:
        text += "（" + "；".join(f"{b['fileName']}·{b['kind']} {b['rowCount']} 行" for b in a["batches"]) + "）"
    if a["status"] == "已绑定":
        text += f" → 已绑定 {a['boundEmployeeName'] or '（姓名未知）'}"
    elif a["status"] == "已忽略":
        text += " 【已忽略】"
    return text


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    status = str(arguments.get("status") or "待处理").strip()
    keyword = str(arguments.get("filter") or "").strip()
    structured = {"status": status, "filter": keyword, "totalCount": 0, "returned": 0, "accounts": [], "outcome": "none"}
    if status not in STATUSES:
        return ToolOutcome(f"没有「{status}」这个状态；可选：{'、'.join(STATUSES)}", structured, is_error=True)
    code = None if status == "全部" else reverse("unbound_status", status)
    try:
        body = await api.list_unbound_accounts(token, status=code, filter=keyword or None, max_results=MAX)
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}", structured, is_error=True)

    accounts = [_view(i) for i in body.get("items") or []]
    total = body.get("totalCount") or len(accounts)
    structured.update(totalCount=total, returned=len(accounts), accounts=accounts, outcome="found" if accounts else "none")
    echo = f"状态：{status}" + (f" / 关键字「{keyword}」" if keyword else "")
    basis = "导入时按姓名没能自动绑定的账号；暂存行是这些账号被跳过、等绑定后补入的打卡与审批。"
    if not accounts:
        return ToolOutcome(four_parts(echo, f"没有{status}的账号。" if status != "全部" else "没有任何账号。", basis,
                                      "如果刚导入过文件却看不到，确认导入已完成；也可以换个状态或去掉关键字再查。"), structured)
    conclusion = f"共 {total} 个：\n" + "\n".join(f"  - {_line(a)}" for a in accounts)
    if total > len(accounts):
        conclusion += f"\n只列了前 {len(accounts)} 个，还有 {total - len(accounts)} 个，用 filter 缩小。"
    nxt = ("要绑定就说账号和绑给谁，我先预览；外包、测试账号可以忽略。" if status in ("待处理", "全部")
           else "要处理其中某个账号，告诉我账号，我先预览。")
    return ToolOutcome(four_parts(echo, conclusion, basis, nxt), structured)


SPEC = ToolSpec(name="hrc_list_unbound_accounts", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Employees", handler=run)
