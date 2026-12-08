import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import setup_issues

BASE = "http://host:8080"
ROWS = {"items": [
    {"type": 0, "employeeId": "e1", "employeeNo": None, "employeeName": "张三", "departmentName": "研发中心/平台组", "gapFrom": "2026-08-01", "gapTo": "2026-08-31", "missingDays": 22},
    {"type": "RuleConflict", "employeeId": "e2", "employeeName": "李四", "departmentName": "检测中心", "ruleName": "研发中心/DQA部、检测中心", "assignedGroupName": "大小周考勤、检测考勤",
     "conflictingRules": [{"ruleId": "r1", "targetName": "研发中心/DQA部", "attendanceGroupName": "大小周考勤", "priority": 0, "isTarget": False},
                          {"ruleId": "r2", "targetName": "检测中心", "attendanceGroupName": "检测考勤", "priority": 0, "isTarget": False}]},
], "probeFailed": True}


async def test_groups_by_type_and_lists_conflicts_per_person(mock_api):
    mock_api.get("/api/attendance/periods/2026-08/setup-issues").mock(return_value=httpx.Response(200, json=ROWS))

    out = await setup_issues.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    s = out.structured
    assert s["total"] == 2 and s["probeFailed"] is True
    assert [g["type"] for g in s["groups"]] == ["无分配", "规则冲突"]
    conflict = s["groups"][1]["items"][0]
    assert [r["targetName"] for r in conflict["conflictingRules"]] == ["研发中心/DQA部", "检测中心"]
    assert "排班探测失败" in out.text
    assert "Attendance:" not in out.text


async def test_type_filter_accepts_chinese_and_passes_enum_name(mock_api):
    route = mock_api.get("/api/attendance/periods/2026-08/setup-issues").mock(return_value=httpx.Response(200, json={"items": [], "probeFailed": False}))

    out = await setup_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "type": "规则冲突"})

    assert route.calls.last.request.url.params["Type"] == "RuleConflict"
    assert out.structured["total"] == 0 and "没有" in out.text


async def test_department_name_must_be_unambiguous(mock_api):
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": [{"id": "d1", "name": "生产部"}, {"id": "d2", "name": "生产部"}]}))

    out = await setup_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "department": "生产部"})

    assert out.structured["outcome"] == "ambiguous_department" and "生产部" in out.text


UNBOUND_AND_ROSTER_ROWS = {"items": [
    {"type": 11, "employeeId": None, "employeeName": None, "weComAccount": "yance8", "seenNames": ["王五", "王伍"], "pendingRowCount": 5},
    {"type": 6, "employeeId": "e3", "employeeName": "赵六", "departmentName": "生产部", "ruleName": "生产部",
     "assignedGroupName": "花名册-生产组", "assignedSource": 4},
], "probeFailed": False}


async def test_unbound_account_row_and_roster_sourced_mismatch(mock_api):
    mock_api.get("/api/attendance/periods/2026-08/setup-issues").mock(return_value=httpx.Response(200, json=UNBOUND_AND_ROSTER_ROWS))

    out = await setup_issues.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    s = out.structured
    assert s["total"] == 2
    assert [g["type"] for g in s["groups"]] == ["有暂存行未处理的账号", "企微规则与分配不一致"]
    unbound_item = s["groups"][0]["items"][0]
    assert unbound_item["employeeId"] is None
    assert "yance8" in out.text


async def test_roster_type_rows_explain_dates(mock_api):
    rows = {"items": [
        {"type": 10, "employeeId": "e4", "employeeNo": None, "employeeName": "钱七", "departmentName": "生产部",
         "gapFrom": "2026-08-03", "gapTo": "2026-08-20", "missingDays": 0},
        {"type": 10, "employeeId": "e5", "employeeNo": None, "employeeName": "孙八", "departmentName": "生产部",
         "gapFrom": "2026-08-01", "gapTo": "2026-08-31", "missingDays": 22},
    ], "probeFailed": False}
    mock_api.get("/api/attendance/periods/2026-08/setup-issues").mock(return_value=httpx.Response(200, json=rows))
    out = await setup_issues.run(HrcApi(BASE), "tok", {"period": "2026-08"})
    details = [i["detail"] for i in out.structured["groups"][0]["items"]]
    # 不在花名册：0 天在职与有在职天数分开说
    assert "2026-08-03～2026-08-20" in details[0] and "没有在职天数但有打卡" in details[0]
    assert "在职 22 天" in details[1]

    rows = {"items": [
        {"type": 12, "employeeId": "e6", "employeeNo": None, "employeeName": "周九", "departmentName": "生产部",
         "gapFrom": "2026-08-20", "gapTo": "2026-08-25", "missingDays": 4},
    ], "probeFailed": False}
    route = mock_api.get("/api/attendance/periods/2026-08/setup-issues").mock(return_value=httpx.Response(200, json=rows))
    out = await setup_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "type": "离职后仍有打卡"})
    assert route.calls.last.request.url.params["Type"] == "PunchAfterLeave"
    assert out.structured["groups"][0]["type"] == "离职后仍有打卡"
    detail = out.structured["groups"][0]["items"][0]["detail"]
    assert "4 天" in detail and "2026-08-20～2026-08-25" in detail


async def test_rows_name_the_wecom_account_not_the_employee_number(mock_api):
    rows = {"items": [{"type": 0, "employeeId": "e1", "employeeNo": "A001", "weComAccount": "zhangsan", "employeeName": "张三", "departmentName": "生产部", "gapFrom": "2026-08-01", "gapTo": "2026-08-31", "missingDays": 22},
                      {"type": 0, "employeeId": "e2", "employeeNo": "A002", "weComAccount": None, "employeeName": "李四", "departmentName": "生产部"}], "probeFailed": False}
    mock_api.get("/api/attendance/periods/2026-08/setup-issues").mock(return_value=httpx.Response(200, json=rows))
    out = await setup_issues.run(HrcApi(BASE), "tok", {"period": "2026-08"})
    assert "zhangsan" in out.text and "无企微账号" in out.text and "A001" not in out.text and "工号" not in out.text


async def test_leave_to_confirm_can_be_filtered_and_names_both_dates(mock_api):
    route = mock_api.get("/api/attendance/periods/2026-08/setup-issues").mock(return_value=httpx.Response(200, json={"items": [
        {"type": 16, "employeeId": "e1", "employeeName": "甲", "weComAccount": "a1", "gapFrom": "2026-08-20", "gapTo": "2026-08-21"}], "probeFailed": False}))
    out = await setup_issues.run(HrcApi(BASE), "tok", {"period": "2026-08", "type": "离职待确认"})
    assert route.calls.last.request.url.params["Type"] == "LeaveToConfirm"
    assert out.structured["groups"][0]["type"] == "离职待确认"
    text = str(out.structured["groups"][0])
    assert "2026-08-20" in text and "2026-08-21" in text
