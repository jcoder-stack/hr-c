import io

import pytest
from openpyxl import Workbook

from hrc_mcp.reconcile_sheet import SheetError, read_report
from tests.reconcile_fixtures import csv_bytes, xlsx_bytes


def test_two_row_header_is_merged_and_people_are_located_by_account():
    sheet = read_report("9月.xlsx", xlsx_bytes())
    assert sheet.header[:5] == ["姓名", "账号", "所属规则", "部门", "职务"]
    assert [p.account for p in sheet.people] == ["账号甲", "账号乙"]
    first = sheet.people[0]
    assert first.name == "张甲" and first.department == "研发部"
    assert first.cells["应出勤天数"].text == "20" and first.cells["实际出勤天数"].text == "19.5"
    assert first.cells["补卡次数"].text == "2"


def test_identity_columns_are_skipped_and_day_columns_are_not_compared():
    sheet = read_report("9月.xlsx", xlsx_bytes())
    summary = sheet.summary()
    assert "职务" not in summary.unknown and "工号" not in summary.unknown and "所属规则" not in summary.unknown
    assert summary.not_compared == 3  # 两个逐日列 + 加班列
    assert summary.compared[:3] == ["应出勤天数", "实际出勤天数", "迟到次数"]
    assert summary.unknown == ["新奇指标"]


def test_single_header_csv_with_bom():
    sheet = read_report("9月.csv", csv_bytes())
    assert [p.account for p in sheet.people] == ["账号甲", "账号乙"]
    assert sheet.summary().compared == ["应出勤天数", "迟到次数"]


def test_blank_account_rows_are_dropped():
    sheet = read_report("9月.xlsx", xlsx_bytes(people=[("账号甲", "张甲", "r", "d", "j", "1", "20", "20", "0", "0", "0", "x", "0", "A", "A"),
                                                         ("", "合计", "", "", "", "", "20", "", "", "", "", "", "", "", "")]))
    assert [p.account for p in sheet.people] == ["账号甲"]


def test_unreadable_files_are_rejected_with_a_reason():
    for name, content, expect in [
        ("a.xlsx", b"not a zip", "不是有效的 xlsx"),
        ("a.pdf", b"x", "只收 xlsx 或 csv"),
        ("a.csv", "姓名,部门\n张,研发\n".encode(), "账号"),
        ("a.csv", "姓名,账号,备注\n张,账号甲,x\n".encode(), "认得出的企微考勤列"),
        ("a.csv", "姓名,账号,应出勤天数(天)\n".encode(), "没有读到任何人"),
    ]:
        with pytest.raises(SheetError, match=expect):
            read_report(name, content)


def test_cells_keep_display_decimals_and_expose_a_half_day_gap(knowledge_dir):
    from hrc_mcp import wecom_report as wr
    from hrc_mcp.knowledge import KnowledgeBase
    wb = Workbook()
    ws = wb.active
    ws.append(["姓名", "账号", "所属规则", "应出勤天数(天)", "病假(天)", "实际出勤天数(天)"])
    ws.append(["张甲", "账号甲", "r", 22, 1.5, 24])
    ws["D2"].number_format = "0"
    ws["E2"].number_format = "0.0"
    ws["F2"].number_format = "0.0"
    out = io.BytesIO()
    wb.save(out)
    person = read_report("a.xlsx", out.getvalue()).people[0]
    assert person.cells["应出勤天数"].text == "22" and person.cells["病假"].text == "1.5"
    # 整数单元格按 0.0 格式显示时带一位小数，半天差距才看得出来
    assert person.cells["实际出勤天数"].text == "24.0" and person.cells["实际出勤天数"].decimals == 1
    summary = {"scheduledDays": 22, "actualWorkDays": 23.5, "settlementMode": 0,
               "leaveByType": [{"leaveType": "Sick", "minutes": 720, "days": 1.5}]}
    result = wr.compare_person(person, summary, 0, 0, KnowledgeBase.load(knowledge_dir), wr.column_precision([person]))
    actual = next(c for c in result.columns if c.key == "实际出勤天数")
    assert actual.status == "differ" and actual.ours == 23.5
