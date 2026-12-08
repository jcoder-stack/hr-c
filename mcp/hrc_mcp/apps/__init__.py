from pathlib import Path

CALENDAR_URI = "ui://hrc/calendar.html"
BULK_URI = "ui://hrc/bulk-import.html"
APP_MIME = "text/html;profile=mcp-app"

# 模块加载时读一次：页面随包发布，运行期不会变
_CALENDAR_HTML = (Path(__file__).parent / "calendar.html").read_text(encoding="utf-8")
_BULK_HTML = (Path(__file__).parent / "bulk-import.html").read_text(encoding="utf-8")
PAGES = {CALENDAR_URI: ("hrc-calendar", _CALENDAR_HTML), BULK_URI: ("hrc-bulk-import", _BULK_HTML)}


def calendar_html() -> str:
    return _CALENDAR_HTML


def bulk_html() -> str:
    return _BULK_HTML
