"""把企微月报文件（xlsx 或 csv）读成「表头 + 一人一行」。列怎么认、哪些不比，全部复用 wecom_report，这里只管读表。"""
import csv
import io
import re
import zipfile
from dataclasses import dataclass
from pathlib import PurePath

from openpyxl import load_workbook

from .wecom_report import _BY_KEY, _IDENTITY, _IGNORED_IDENTITY, ParsedPerson, _base_key, _is_not_compared, parse_person

# 企微月报的标题行在表头之前，最多往下找这么多行就放弃（技术上限）
_HEADER_SEARCH_ROWS = 10
_ACCOUNT_KEYS = {k for k, v in _IDENTITY.items() if v == "account"}
# 两行表头里，上一行只有这些列有用（其余是「基础信息」之类的分组名）
_UPPER_KEPT = set(_IDENTITY) | _IGNORED_IDENTITY
_DECIMAL_FORMAT = re.compile(r"0\.(0+)")


class SheetError(Exception):
    """文件读不了；message 是给 HR 看的拒收原因。"""

    def __init__(self, message: str):
        super().__init__(message)
        self.message = message


@dataclass(frozen=True)
class HeaderSummary:
    compared: list[str]  # 会比的列，按月报里的顺序
    not_compared: int  # 传了但不比的列数（逐日列、加班列等）
    unknown: list[str]  # 认不出、整列不比的列


@dataclass
class ReportSheet:
    header: list[str]
    people: list[ParsedPerson]

    def summary(self) -> HeaderSummary:
        probe = parse_person({h: None for h in self.header})
        return HeaderSummary(list(probe.cells), len(probe.not_compared), list(probe.unknown))


def read_report(filename: str, content: bytes) -> ReportSheet:
    suffix = PurePath(filename).suffix.lower()
    if suffix == ".xlsx":
        rows = _xlsx_rows(content)
    elif suffix == ".csv":
        rows = _csv_rows(content)
    else:
        raise SheetError("只收 xlsx 或 csv 格式的企微月报，请换一个文件")
    return _to_sheet(rows)


def _xlsx_rows(content: bytes) -> list[list[str]]:
    try:
        wb = load_workbook(io.BytesIO(content), read_only=True, data_only=True)
    except (zipfile.BadZipFile, KeyError, OSError, ValueError):
        raise SheetError("这个文件不是有效的 xlsx，请从企微导出月报后直接上传，不要改扩展名") from None
    try:
        ws = wb.worksheets[0] if wb.worksheets else None
        if ws is None:
            raise SheetError("这个文件里没有工作表")
        return [[_cell_text(c) for c in row] for row in ws.iter_rows()]
    finally:
        wb.close()


def _cell_text(cell) -> str:
    value = cell.value
    if value is None:
        return ""
    if isinstance(value, (int, float)) and not isinstance(value, bool):
        # 数值格子丢了显示格式：按单元格的格式补回小数位（整数值配「0.0」格式时企微显示 24.0），精度由此而来
        m = _DECIMAL_FORMAT.search(getattr(cell, "number_format", None) or "")
        if m:
            return f"{value:.{len(m.group(1))}f}"
        return str(int(value)) if float(value).is_integer() else repr(value)
    return str(value).strip()


def _csv_rows(content: bytes) -> list[list[str]]:
    for encoding in ("utf-8-sig", "gb18030"):
        try:
            text = content.decode(encoding)
            break
        except UnicodeDecodeError:
            continue
    else:
        raise SheetError("这个 csv 的编码读不了，请另存为 UTF-8 的 csv 或直接用 xlsx")
    return [[c.strip() for c in row] for row in csv.reader(io.StringIO(text))]


def _recognised(cell: str) -> bool:
    key = _base_key(cell)
    return bool(key) and (key in _BY_KEY or _is_not_compared(key))


def _to_sheet(rows: list[list[str]]) -> ReportSheet:
    top = next((i for i, row in enumerate(rows[:_HEADER_SEARCH_ROWS]) if any(_base_key(c) in _ACCOUNT_KEYS for c in row)), None)
    if top is None:
        raise SheetError("没有找到「账号」列，这不像企微导出的月报。请确认上传的是企微的月报表，不是别的表")
    header, first_data = rows[top], top + 1
    # 企微月报的表头分两行：上一行是姓名 / 账号 / 所属规则和各组名，下一行才是具体指标
    if first_data < len(rows) and sum(_recognised(c) for c in rows[first_data]) > sum(_recognised(c) for c in header):
        lower = rows[first_data]
        width = max(len(header), len(lower))
        header = [(lower[i] if i < len(lower) and lower[i] else (header[i] if i < len(header) and _base_key(header[i]) in _UPPER_KEPT else ""))
                  for i in range(width)]
        first_data += 1
    columns = [(i, name) for i, name in enumerate(header) if name]
    people = []
    for row in rows[first_data:]:
        raw = {name: row[i] if i < len(row) else "" for i, name in columns}
        person = parse_person(raw)
        if person.account:
            people.append(person)
    if not people:
        raise SheetError("没有读到任何人：账号列下面是空的")
    summary = ReportSheet(header, people).summary()
    if not summary.compared:
        raise SheetError("表里没有认得出的企微考勤列（如应出勤天数、迟到次数），这不像企微导出的月报")
    return ReportSheet([name for _, name in columns], people)
