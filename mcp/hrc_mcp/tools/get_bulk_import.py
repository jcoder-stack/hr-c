import asyncio
import time

from ..auth import unverified_claims
from ..backend import BackendError, HrcApi
from ..bulk import RUNNING, items, recalculating, settled, month_warnings, render_execution, render_preview, result_batch_ids, site_url, status, summary, trial_batch_ids
from ..changes.bulk_imports import load_details
from ..labels import label
from ..text import four_parts
from ..upload_store import UploadStore
from . import ToolOutcome

RESOURCE_URL = ""  # build_app 注入
UPLOADS: UploadStore | None = None  # build_app 注入
# 找「我最近一次」时翻的条数；后端按创建时间倒序，技术参数
RECENT = 20
# 技术参数：单次等待上限要低于客户端的请求超时（常见 60 秒）；同一任务累计最多等这么久，之后由 HR 来问；等待中每隔几秒重查一次
WAIT_MAX_SECONDS = 50
WAIT_BUDGET_SECONDS = 300
POLL_SECONDS = 5
# 任务 Id → 第一次等待的时刻；只在本进程内记，重启后从头计
_WAITED: dict[str, float] = {}
_sleep = asyncio.sleep

INPUT_SCHEMA = {"type": "object", "properties": {
    "task_id": {"type": "string", "description": "任务 Id，可省略"},
    "upload_link": {"type": "string", "description": "只供导入卡片使用：凭上传链接找回它建出的任务"},
    "text": {"type": "boolean", "description": "默认不带；只有 HR 明确说没看到卡片、要看文字版时才设为 true，一定给完整文字"},
    "wait_seconds": {"type": "integer", "minimum": 0, "maximum": WAIT_MAX_SECONDS,
                     "description": f"没出结果时在服务端最多等几秒（不超过 {WAIT_MAX_SECONDS}）；同一任务累计最多等 {WAIT_BUDGET_SECONDS // 60} 分钟"}}}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "outcome": {"type": "string", "description": "ok / none / error；带 upload_link 时链接还没传过为 awaiting_upload，已失效为 link_gone"}, "taskId": {"type": "string"}, "status": {"type": "string"},
    "settled": {"type": "boolean", "description": "已出结果或在等 HR（待确认、已放弃、已停止、导入与勾选周期的核算都完成）"},
    "waitLeftSeconds": {"type": "integer", "description": "这个任务还能用 wait_seconds 等多少秒；0 表示已等满，HR 问时再查"},
    "blockers": {"type": "array", "items": {"type": "string"}},
    "periods": {"type": "array", "items": {"type": "object"}, "description": "各周期：code、runStatus、skip、progress（done/total/failed 天，核算中才有）"},
    "preview": {"type": "object", "description": "待确认时才有，给导入卡片：files、checklist（各类文件认到没有）、trials（试运行数字）、"
                                                 "notices（level 为 error 挡住开始或这些行会失败 / warning 要 HR 留意 / info）"}}}


async def _current(api: HrcApi, token: str) -> dict | None:
    active = await api.get_active_bulk_import(token)
    if active:
        return active
    me = str(unverified_claims(token).get("sub"))
    mine = next((t for t in await api.list_bulk_imports(token, RECENT) if str(t.get("creatorId")) == me), None)
    return await api.get_bulk_import(token, mine["id"]) if mine else None


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    task_id = str(arguments.get("task_id") or "").strip()
    wait = arguments.get("wait_seconds") or 0
    if isinstance(wait, bool) or not isinstance(wait, int) or not 0 <= wait <= WAIT_MAX_SECONDS:
        return ToolOutcome(f"wait_seconds 要给 0 到 {WAIT_MAX_SECONDS} 之间的整数。", {"outcome": "error"}, is_error=True)
    link = str(arguments.get("upload_link") or "").strip()
    if link and not task_id:
        upload_token = link.rstrip("/").rsplit("/", 1)[-1]
        assert UPLOADS is not None  # build_app 未注入就调用是接线错误
        task_id = UPLOADS.used_task(upload_token, str(unverified_claims(token).get("sub"))) or ""
        if not task_id:
            # 链接还没用过：卡片照旧显示上传区
            pending = UPLOADS.peek(upload_token)
            return ToolOutcome("这个上传链接还没有传过文件。" if pending else "这个上传链接已失效，请在对话里重新要一个。",
                               {"outcome": "awaiting_upload" if pending else "link_gone"})
    try:
        task = await api.get_bulk_import(token, task_id) if task_id else await _current(api, token)
        if task is None:
            return ToolOutcome(four_parts("看批量导入", "没有找到你发起的批量导入。", "未结束的任务与你最近发起的都没有。",
                                          "要导入就先用 hrc_bulk_import（带 month）要上传链接。"), {"outcome": "none"})
        left = _wait_left(task["id"])
        if wait and not settled(task) and left:
            deadline = time.monotonic() + min(wait, left)
            _WAITED.setdefault(task["id"], time.monotonic())
            while not settled(task) and time.monotonic() < deadline:
                await _sleep(POLL_SECONDS)
                task = await api.get_bulk_import(token, task["id"])
            left = _wait_left(task["id"])
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}", {"outcome": "error"}, is_error=True)

    runs, unreadable = await _runs(api, token, task)
    details: dict[str, dict] = {}

    st = status(task)
    waited_out = wait > 0 and not settled(task) and not left
    page = f"网页上也能看这个任务（只供查看，操作都能在对话里完成）：{site_url(RESOURCE_URL)}/imports/bulk/{task['id']}"
    if st == "预览中":
        names = "、".join(f.get("fileName") or "" for f in task.get("files") or [])
        text = four_parts("看批量导入", f"已收到 {names}，正在识别与预览，通常一分钟内完成。", page, "过一会儿 HR 再问时重新查。")
    elif st == "待确认":
        nxt = ("预览没问题就用 hrc_preview_change 的 bulk_import_start 预览开始；要移出某个文件用 bulk_import_item，改月份或重算周期用 bulk_import_options，"
               "不要了用 bulk_import_discard。")
        if month_warnings(task):
            nxt = "所属月份和花名册文件名对不上：先请 HR 确认月份，再谈开始。" + nxt
        details = await load_details(api, token, trial_batch_ids(task))
        text = four_parts("看批量导入的预览", render_preview(task, details), page, nxt)
    elif st == "已放弃":
        # 等待后台作业或核算中放弃的任务，文件早已导入，只是不再自动核算
        if any(label("bulk_item_outcome", i.get("outcome")) == "已导入" for _, i in items(task)):
            body = render_execution(task, runs, await load_details(api, token, result_batch_ids(task))) + "\n已放弃自动核算：已导入的数据不受影响，没发起的周期要重算时，问过 HR 后用 hrc_recalculate 在对话里重算。"
        else:
            body = "这个任务已放弃，没有导入任何数据。"
        text = four_parts("看批量导入", body, page, "要重新导入就用 hrc_bulk_import（带 month）要新链接。")
    else:
        nxt = ("核算还在跑。" if st in ("导入中", "等待后台作业", "核算中")
               else "重算还在跑，跑完前各周期的数字还没更新，先不要据此下结论。" if recalculating(task)
               else "花名册整份导入失败，后面的文件都没导入：改好花名册后用 hrc_bulk_import（带 month）要新链接重新导入。" if st == "已停止"
               else "已结束；数字以各周期工作台为准。")
        details = await load_details(api, token, result_batch_ids(task))
        if details:
            nxt += "失败的行按原因列在上面；处理办法看原因（如先在 HR.C【员工分配】处理重叠的分配、先导花名册给账号建档），处理后只重导那份文件；完整清单在 HR.C【导入记录】里这份文件的报告。"
        text = four_parts("看批量导入的进度", render_execution(task, runs, details), page, nxt)
    tail = ""
    if not settled(task):
        tail += ("\n已经等满 5 分钟还没结束：告诉 HR 还在跑，HR 再问时再查（不带 wait_seconds）。" if waited_out
                 else f"\n还没结束，可以再带 wait_seconds 调用继续等（这个任务还能等 {left} 秒）。" if wait
                 else "\nHR 问进度时再查。")
    if unreadable:
        tail += "\n部分周期的核算进度读不到（可能没有考勤核算的查看权限），状态以网页的任务页为准。"
    structured = {"outcome": "ok", **summary(task, runs, details if st == "待确认" else None), "waitLeftSeconds": left}
    # 卡片已经画出预览与进度时，给助手的话只留结论；出了结果的任务照旧给全文，助手要讲后续怎么处理
    card = None if arguments.get("text") is True or st == "预览中" or (settled(task) and st != "待确认") else _card_text(st, structured)
    return ToolOutcome(text + tail, structured, app_text=card + tail if card else None)


def _card_text(st: str, sm: dict) -> str:
    fallback = "HR 说没看到卡片、或要看文字版，就带 text=true 再查一次。"
    if st == "待确认":
        notices = (sm.get("preview") or {}).get("notices") or []
        errors = sum(1 for n in notices if n["level"] == "error")
        warnings = sum(1 for n in notices if n["level"] == "warning")
        blocked, months = sm.get("blockers") or [], sm.get("monthWarnings") or []
        verdict = (f"不能开始导入：有 {len(blocked)} 个阻止项，先处理：" + "；".join(blocked) if blocked
                   else "所属月份和花名册文件名对不上，开始前先请 HR 确认月份。" if months
                   else f"可以开始导入，但有 {errors} 条要处理，不处理的话这些行导入时会失败。" if errors
                   else "没有阻止项，可以开始导入。")
        return four_parts("看批量导入的预览", f"{verdict}提示：要处理 {errors} 条，请留意 {warnings} 条。", "预览全文（文件清单、试运行、每条提示）在对话里的导入卡片上。",
                          "只回一两句话，不要复述卡片：HR 可以直接点卡片上的「开始导入」，也可以在对话里说开始（用 hrc_preview_change 的 bulk_import_start）；"
                          "要移出文件用 bulk_import_item，改月份或重算周期用 bulk_import_options，不要了用 bulk_import_discard。" + fallback)
    progress = "；".join(f"{p['code']} {p['progress']['done']}/{p['progress']['total']} 天" for p in sm.get("periods") or [] if p.get("progress"))
    return four_parts("看批量导入的进度", f"任务状态：{'导入已完成，重算进行中' if st == '已完成' else st}。" + (f"重算进度：{progress}。" if progress else ""),
                      "进度在对话里的导入卡片上自动刷新。", "只回一句话，不要复述卡片。" + fallback)


def _wait_left(task_id: str) -> int:
    now = time.monotonic()
    # 顺手清掉早就等完的任务，免得常驻进程里越攒越多
    for k in [k for k, t in _WAITED.items() if now - t > WAIT_BUDGET_SECONDS * 12]:
        del _WAITED[k]
    started = _WAITED.get(task_id)
    return WAIT_BUDGET_SECONDS if started is None else max(0, int(WAIT_BUDGET_SECONDS - (now - started)))


async def _runs(api: HrcApi, token: str, task: dict) -> tuple[dict[str, dict], bool]:
    runs, unreadable = {}, False
    for p in task.get("periods") or []:
        if p.get("runId") and label("run_status", p.get("runStatus")) in RUNNING:
            try:
                runs[p["runId"]] = await api.get_run(token, p["runId"])
            except BackendError:
                # 核算批次接口要考勤核算的查看权限，只有导入权限的人读不到；任务本身的答案不能因此丢掉
                unreadable = True
    return runs, unreadable
