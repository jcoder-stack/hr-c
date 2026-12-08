"""企微月报样本：假账号、假姓名，版式照真实导出（表头两行、前三列合并单元格）。"""
import io

from openpyxl import Workbook

GROUPS = ["基础信息", None, None, "考勤概况", None, None, None, "异常统计", None, None]
SECOND = ["部门", "职务", "工号", "应出勤天数(天)", "实际出勤天数(天)", "迟到次数(次)", "迟到时长(分钟)", "补卡次数(次)", "新奇指标", "加班-审批单统计(小时)"]
DAYS = ["1\n星期二", "2\n星期三"]
PEOPLE = [
    ("账号甲", "张甲", "规则一", "研发部", "工程师", "001", "20", "19.5", "1", "12", "2", "x", "3", "P", "A"),
    ("账号乙", "李乙", "规则一", "研发部", "工程师", "002", "20", "20", "0", "0", "0", "x", "0", "A", "A"),
]


def xlsx_bytes(title_rows: bool = True, people=PEOPLE) -> bytes:
    wb = Workbook()
    ws = wb.active
    if title_rows:
        ws.append(["企业月报"])
        ws.append(["统计时间：2026-09-01 至 2026-09-30"])
    ws.append(["姓名", "账号", "所属规则", *GROUPS, "每日统计", None])
    # 第二行表头从第 4 列起；前三列在原表里是合并单元格，读出来是空
    ws.append([None, None, None, *SECOND, *DAYS])
    for p in people:
        ws.append([p[1], p[0], p[2], *p[3:]])
    out = io.BytesIO()
    wb.save(out)
    return out.getvalue()


def csv_bytes() -> bytes:
    header = ["姓名", "账号", "所属规则", "部门", "应出勤天数(天)", "迟到次数(次)"]
    return ("﻿" + "\n".join([",".join(header), "张甲,账号甲,规则一,研发部,20,1", "李乙,账号乙,规则一,研发部,20,0"]) + "\n").encode("utf-8")
