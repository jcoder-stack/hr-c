import io
import zipfile
from pathlib import Path

from starlette.requests import Request
from starlette.responses import Response
from starlette.routing import Route

from .skills import SKILL_DIR, skill_files, skill_version

_ROOT = "hr-c-assistant"
# 固定时间戳：同一份技能文件每次构建的字节一致，便于缓存与比对
_FIXED_TIME = (2026, 1, 1, 0, 0, 0)


def version_line(version: str) -> str:
    return (f"Skill version: `{version}`. If the HR.C server instructions name a different version, tell HR this skill is out of date "
            "and offer to update it with hrc_how_to (topic 更新技能).")


def _with_version(skill_md: bytes, version: str) -> bytes:
    """版本行插在 frontmatter 之后第一个一级标题下面：技能一加载模型就看到自己的版本，不用再读文件。
    只改下发的副本，源文件不带这一行，摘要才只取决于源文件。"""
    lines = skill_md.decode("utf-8").split("\n")
    start = 0
    if lines and lines[0].strip() == "---":
        start = next(i for i in range(1, len(lines)) if lines[i].strip() == "---") + 1
    heading = next(i for i in range(start, len(lines)) if lines[i].startswith("# "))
    lines[heading + 1:heading + 1] = ["", version_line(version)]
    if heading + 3 < len(lines) and lines[heading + 3] != "":
        lines.insert(heading + 3, "")
    return "\n".join(lines).encode("utf-8")


def _build_zip(root: Path = SKILL_DIR) -> bytes:
    version = skill_version(root)
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as zf:
        for path in skill_files(root):
            relative = path.relative_to(root).as_posix()
            info = zipfile.ZipInfo(f"{_ROOT}/{relative}", _FIXED_TIME)
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            content = path.read_bytes()
            zf.writestr(info, _with_version(content, version) if relative == "SKILL.md" else content)
    return buffer.getvalue()


def make_skill_route() -> Route:
    # 技能文件随镜像发布，进程内不会变，只生成一次
    payload = _build_zip()

    async def download(_: Request) -> Response:
        return Response(
            content=payload,
            media_type="application/zip",
            headers={"Content-Disposition": 'attachment; filename="hr-c-assistant.zip"'},
        )

    return Route("/mcp/skills/hr-c-assistant.zip", download, methods=["GET"])
