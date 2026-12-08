from io import BytesIO

from openpyxl import Workbook
from openpyxl.styles import Font

from .render import override_side, override_status

HEADERS = ("姓名", "企微账号", "考勤组", "日期", "原排班", "改后排班", "当天是否打卡", "状态")
MEDIA_TYPE = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
_WIDTHS = (12, 18, 16, 12, 26, 26, 12, 8)


def _punched(r: dict) -> str:
    """只有改成休息、这次真会变的天才查当天打卡；没查的留空，查了没取到的写「没取到」。"""
    if not r["punchChecked"]:
        return ""
    if r["punched"] is None:
        return "没取到"
    return "是" if r["punched"] else "否"


def override_workbook(rows: list[dict]) -> bytes:
    """例外排班预览的完整名单，一人一天一行，表头冻结。"""
    wb = Workbook()
    ws = wb.active
    ws.title = "例外排班预览"
    ws.append(HEADERS)
    for cell in ws[1]:
        cell.font = Font(bold=True)
    ws.freeze_panes = "A2"
    for i, width in enumerate(_WIDTHS):
        ws.column_dimensions[chr(ord("A") + i)].width = width
    for r in rows:
        ws.append([r["employeeName"] or "", r["weComAccount"] or "", r["group"] or "没取到", (r["date"] or "")[:10],
                   override_side(r["fromKind"], r["fromShiftName"]), override_side(r["toKind"], r["toShiftName"]), _punched(r), override_status(r)])
    out = BytesIO()
    wb.save(out)
    return out.getvalue()
