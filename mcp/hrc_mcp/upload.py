import asyncio
import time
from datetime import datetime

import httpx
from starlette.datastructures import UploadFile
from starlette.formparsers import MultiPartException, MultiPartParser
from starlette.requests import Request
from starlette.responses import HTMLResponse, JSONResponse, Response
from starlette.routing import Route

from . import audit
from .backend import BackendError, HrcApi, OutgoingFile, Unauthorized
from .days import TENANT_TZ
from .reconcile_sheet import SheetError, read_report
from .reconcile_uploads import ReconcileLink, ReconcileUploadStore
from .upload_page import render_gone, render_page, render_reconcile_page
from .upload_store import UploadEntry, UploadStore

# 令牌在路径里：不让浏览器或中间代理缓存页面，也不让它出现在离站请求的 Referer 里
_PRIVATE = {"Cache-Control": "no-store", "Referrer-Policy": "no-referrer"}


def _json(payload: dict, status: int = 200) -> JSONResponse:
    return JSONResponse(payload, status_code=status, headers=_PRIVATE)


# 对话里的导入卡片跑在宿主的沙箱域名下，要读到上传结果得放行跨域。凭证是路径里的一次性令牌，不靠 cookie，所以放行任意来源
_CORS = {"Access-Control-Allow-Origin": "*", "Access-Control-Allow-Methods": "POST", "Access-Control-Allow-Headers": "Content-Type"}


def _upload_json(payload: dict, status: int = 200) -> JSONResponse:
    return JSONResponse(payload, status_code=status, headers={**_PRIVATE, **_CORS})


def _html(body: str, status: int = 200) -> HTMLResponse:
    return HTMLResponse(body, status_code=status, headers=_PRIVATE)


XLSX = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"


class InMemoryMultiPartParser(MultiPartParser):
    """Starlette 默认超过 1 MB 就把文件写进临时文件；上传页承诺不落盘，所以把阈值抬到 nginx 上限（64 MB）之上。"""

    spool_max_size = 128 * 1024 * 1024


def _deadline(entry: UploadEntry | ReconcileLink) -> str:
    return datetime.fromtimestamp(entry.expires_at, TENANT_TZ).strftime("%m-%d %H:%M")


def _audit(entry: UploadEntry | ReconcileLink, started: float, ok: bool, arguments: dict, error: str | None = None) -> None:
    audit.log({"id": entry.user_id, "name": entry.user_name}, "upload", arguments, ok=ok,
              elapsed_ms=int((time.monotonic() - started) * 1000), error=error, key_id=entry.key_id)


def make_upload_routes(store: UploadStore, api: HrcApi, site: str) -> list[Route]:
    async def page(request: Request) -> Response:
        entry = store.peek(request.path_params["token"])
        if entry is None:
            return _html(render_gone(), 404)
        return _html(render_page(entry.month, _deadline(entry)))

    async def receive(request: Request) -> Response:
        token = request.path_params["token"]
        entry = store.peek(token)
        if entry is None:
            return _upload_json({"ok": False, "message": "链接已失效或已用过，请回到对话重新要一个上传链接"}, 404)
        started = time.monotonic()
        if "content-type" not in request.headers:
            return _upload_json({"ok": False, "message": "上传内容读不了：缺少 Content-Type"}, 400)
        try:
            form = await InMemoryMultiPartParser(request.headers, request.stream()).parse()
        except MultiPartException as err:
            return _upload_json({"ok": False, "message": f"上传内容读不了：{err.message}"}, 400)
        try:
            uploads = [v for k, v in form.multi_items() if k == "files" and isinstance(v, UploadFile)]
            # Office 打开文件时留下的锁文件不是业务数据，由调用方丢弃
            kept = [u for u in uploads if not (u.filename or "").startswith("~$")]
            files = [OutgoingFile(u.filename or "file.xlsx", await u.read(), u.content_type or XLSX) for u in kept]
        finally:
            await form.close()
        dropped = len(uploads) - len(files)
        if not files:
            return _upload_json({"ok": False, "message": "没有收到 xlsx 文件" + ("（Office 临时文件已忽略）" if dropped else "")}, 400)
        arguments = {"fileCount": len(files), "totalBytes": sum(len(f.content) for f in files), "droppedLockFiles": dropped}
        try:
            task = await api.create_bulk_import(entry.access_token, files, entry.month)
        except Unauthorized:
            store.consume(token)
            _audit(entry, started, False, arguments, "unauthorized")
            return _upload_json({"ok": False, "message": "登录已过期，请回到对话重新要一个上传链接"}, 401)
        except BackendError as err:
            _audit(entry, started, False, arguments, err.message)
            return _upload_json({"ok": False, "message": err.message}, 422)
        except httpx.HTTPError:
            # 请求可能已经到了后端：保留链接，让 HR 先核对有没有任务再决定是否重传
            _audit(entry, started, False, arguments, "backend unreachable")
            return _upload_json({"ok": False, "message": "没有连上 HR.C 后台，任务可能已经建好也可能没有：先回到对话说「看看导入预览」核对，没有任务再用这个链接重传"}, 502)
        store.consume(token, task["id"])
        _audit(entry, started, True, {**arguments, "taskId": task["id"]})
        return _upload_json({"ok": True, "taskId": task["id"], "fileCount": len(files), "droppedLockFiles": dropped,
                      "taskUrl": f"{site}/imports/bulk/{task['id']}"})

    async def preflight(request: Request) -> Response:
        return Response(status_code=204, headers={**_PRIVATE, **_CORS})

    return [Route("/mcp/upload/{token}", page, methods=["GET"]), Route("/mcp/upload/{token}", receive, methods=["POST"]),
            Route("/mcp/upload/{token}", preflight, methods=["OPTIONS"])]


def make_reconcile_routes(store: ReconcileUploadStore) -> list[Route]:
    """对账上传：文件只在内存里读，只留解析后的人员行；不调后端、不落盘。"""

    async def page(request: Request) -> Response:
        link = store.link(request.path_params["token"])
        if link is None:
            return _html(render_gone(reusable=True), 404)
        return _html(render_reconcile_page(link.period, _deadline(link)))

    async def receive(request: Request) -> Response:
        token = request.path_params["token"]
        link = store.link(token)
        if link is None:
            return _json({"ok": False, "message": "链接已失效，请回到对话重新要一个上传链接"}, 404)
        started = time.monotonic()
        # 先看声明的长度再读：超限的请求不进解析器
        try:
            declared = int(request.headers.get("content-length") or 0)
        except ValueError:
            return _json({"ok": False, "message": "上传内容读不了：Content-Length 不是数字"}, 400)
        if declared > InMemoryMultiPartParser.spool_max_size:
            store.discard(link.upload_id)
            return _json({"ok": False, "message": "文件太大，请确认上传的是企微月报"}, 413)
        if "content-type" not in request.headers:
            return _json({"ok": False, "message": "上传内容读不了：缺少 Content-Type"}, 400)
        try:
            form = await InMemoryMultiPartParser(request.headers, request.stream(), max_files=1).parse()
        except MultiPartException as err:
            return _json({"ok": False, "message": f"上传内容读不了：{err.message}"}, 400)
        try:
            uploads = [v for k, v in form.multi_items() if k == "file" and isinstance(v, UploadFile)]
            if not uploads:
                return _json({"ok": False, "message": "没有收到文件"}, 400)
            name, content = uploads[0].filename or "", await uploads[0].read()
        finally:
            await form.close()
        if len(content) > InMemoryMultiPartParser.spool_max_size:
            store.discard(link.upload_id)
            return _json({"ok": False, "message": "文件太大，请确认上传的是企微月报"}, 413)
        arguments = {"fileBytes": len(content)}
        try:
            sheet = await asyncio.to_thread(read_report, name, content)
        except Exception as err:
            # 重传被拒：上一份不能留着，否则模型会拿过期的表去比；坏文件的底层异常不回显
            store.discard(link.upload_id)
            message = err.message if isinstance(err, SheetError) else "这个文件读不了：不是有效的 xlsx 或 csv，请从企微导出月报后直接上传"
            _audit(link, started, False, arguments, message)
            return _json({"ok": False, "message": message}, 422)
        if store.put(token, sheet) is None:
            return _json({"ok": False, "message": "链接已失效，请回到对话重新要一个上传链接"}, 404)
        summary = sheet.summary()
        _audit(link, started, True, {**arguments, "people": len(sheet.people)})
        return _json({"ok": True, "people": len(sheet.people), "compared": summary.compared, "notCompared": summary.not_compared, "unknown": summary.unknown})

    return [Route("/mcp/reconcile-upload/{token}", page, methods=["GET"]), Route("/mcp/reconcile-upload/{token}", receive, methods=["POST"])]
