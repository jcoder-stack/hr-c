import urllib.parse

from starlette.requests import Request
from starlette.responses import PlainTextResponse, Response
from starlette.routing import Route

from .backend import BackendError, Forbidden, HrcApi, Unauthorized
from .download_store import DownloadStore


def _attachment(content: bytes, media_type: str, filename: str) -> Response:
    return Response(content=content, media_type=media_type,
                    headers={"Content-Disposition": f"attachment; filename*=UTF-8''{urllib.parse.quote(filename)}"})


def make_download_route(store: DownloadStore, api: HrcApi) -> Route:
    async def download(request: Request) -> Response:
        # 先作废令牌再拉后端：两次点击（或链接被转发）都不该都拉到后端
        token = request.path_params["token"]
        entry = store.take(token)
        if entry is None:
            if store.is_generated(token):
                return PlainTextResponse("链接已过期或已下载过；要再下，请重新预览这项改动", status_code=404)
            return PlainTextResponse("链接已失效或已使用过，请回到对话里重新导出", status_code=404)
        if entry.content is not None:
            return _attachment(entry.content, entry.media_type, entry.filename)
        try:
            file = await api.fetch_file(entry.access_token, entry.path, entry.params)
        except Unauthorized:
            return PlainTextResponse("登录已过期，请回到对话重新导出", status_code=401)
        except (Forbidden, BackendError):
            return PlainTextResponse("后端导出失败，请回到对话重新导出", status_code=502)
        return _attachment(file.content, file.content_type, file.filename)

    return Route("/mcp/download/{token}", download, methods=["GET"])
