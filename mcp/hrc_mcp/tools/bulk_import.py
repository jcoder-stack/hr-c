"""批量导入一个工具：要上传链接与看任务合在一起，按有没有任务、给没给月份决定做哪件事，模型不用先猜调哪个。"""
from ..apps import BULK_URI
from ..backend import BackendError, HrcApi
from ..text import four_parts
from . import ToolOutcome, ToolSpec, bulk_import_link, get_bulk_import

DESCRIPTION = (
    "批量导入：HR 要导某个月的数据、问导入的预览或进度、导完的结果时都用它。"
    "给 month（yyyy-MM，先问 HR 导的是哪个月，不要自己猜）且没有未结束的任务时，给一次性上传链接：支持界面的客户端在对话里显示上传卡片，"
    "文件拖进卡片即可，不支持或卡片里传不了时用链接在浏览器里传；系统按 sheet 认种类、对花名册试运行，停在待确认。"
    "已有未结束的任务（同一时间只能有一个）就讲那个任务，不再发链接。不给 month 时讲未结束的那个任务，没有则讲你最近一次发起的。"
    "待确认时讲预览（每个文件认成了什么、试运行、阻止项、会重算哪些周期），导入后讲结果、待绑定账号与各期核算进度。"
    "HR 刚说传好了、或刚开始导入时，带 wait_seconds=50：没出结果会在服务端等着，出结果或到时间就返回；还没结束可以再带 wait_seconds 调，"
    "同一任务累计最多等 5 分钟，等满后告诉 HR 还在跑、HR 问时再查。不带 wait_seconds 时不要在一轮回复里反复查。"
    "开始、改月份或重算周期、移出某个文件、放弃，都用 hrc_preview_change 的 bulk_import_* 先预览；卡片上也能直接点「开始导入」。"
    "upload_link 只供导入卡片使用，不要自己填。不要用它导单个文件或回滚导入——那两件事只能在 HR.C 界面做；"
    "也不要用它看单个导入批次的逐行报告（在 HR.C 导入报告页）或待绑定账号的明细（用 hrc_list_unbound_accounts）。"
)
INPUT_SCHEMA = {"type": "object", "properties": {
    "month": {"type": "string", "description": "要导入的所属月份 yyyy-MM，由 HR 说；只在要上传新文件时给"},
    **get_bulk_import.INPUT_SCHEMA["properties"]}}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    **get_bulk_import.OUTPUT_SCHEMA["properties"],
    **{k: v for k, v in bulk_import_link.OUTPUT_SCHEMA["properties"].items() if k not in get_bulk_import.OUTPUT_SCHEMA["properties"]},
    "outcome": {"type": "string", "description": "issued（发了上传链接）/ ok（讲了任务）/ none / error；带 upload_link 时链接还没传过为 awaiting_upload，已失效为 link_gone"}}}


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    if arguments.get("task_id") or arguments.get("upload_link") or not str(arguments.get("month") or "").strip():
        return await get_bulk_import.run(api, token, arguments)
    try:
        active = await api.get_active_bulk_import(token)
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}", {"outcome": "error"}, is_error=True)
    if not active:
        return await bulk_import_link.run(api, token, arguments)
    # 已有未结束的任务：讲那个任务，不再发链接
    out = await get_bulk_import.run(api, token, {k: v for k, v in arguments.items() if k != "month"})
    note = "已经有一个没结束的批量导入（同一时间只能有一个），没有发新链接；要导新文件先处理完它，不要了就用 hrc_preview_change 的 bulk_import_discard 先预览放弃。\n"
    return ToolOutcome(note + out.text, out.structured, out.is_error, note + out.app_text if out.app_text else None)


SPEC = ToolSpec(name="hrc_bulk_import", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Imports", any_of=("Attendance.Imports.Create",), handler=run, ui_uri=BULK_URI)
