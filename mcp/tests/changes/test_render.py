
from hrc_mcp.changes.render import render_expansion
from hrc_mcp.periods import parse_periods

PERIODS = parse_periods([
    {"code": "2026-08", "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "status": 1, "summarizedAtUtc": None, "summarizedEmployees": 0},
    {"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0}])
PLAN = {"ruleId": "r1", "created": 1, "updated": 0, "closed": 1, "changes": [
    {"employeeId": "e1", "employeeName": "张三", "employeeNo": "E001", "weComAccount": "zhangsan", "kind": 0, "toGroupName": "大小周考勤", "fromGroupName": None, "from": "2026-08-20", "to": None, "reason": 0},
    {"employeeId": "e2", "employeeName": "李四", "employeeNo": "E002", "kind": "Close", "fromGroupName": "产品A考勤", "toGroupName": None, "from": "2026-07-01", "to": "2026-09-10", "reason": "NoLongerMember"}],
    "conflicts": [{"employeeId": "e3", "employeeName": "王五", "employeeNo": "E003", "weComAccount": "wangwu", "rules": [
        {"ruleId": "r1", "targetName": "三班倒", "attendanceGroupName": "大小周考勤", "priority": 0, "isTarget": True},
        {"ruleId": "r2", "targetName": "夜班组", "attendanceGroupName": "产品A考勤", "priority": 0, "isTarget": False}]}],
    "overriddenMoreSpecificRules": 0, "newConflictEmployees": 1}


def test_render_lists_changes_conflicts_and_months():
    text, s = render_expansion(PLAN, PERIODS)
    assert s["changes"][0]["kind"] == "新建分配" and s["changes"][1]["reason"] == "不再是成员"
    assert s["conflicts"][0]["account"] == "wangwu" and s["conflicts"][0]["rules"][0]["isTarget"] is True
    assert [m["code"] for m in s["months"]["open"]] == ["2026-09"] and s["months"]["closed"] == ["2026-08"]
    assert s["changes"][0]["account"] == "zhangsan" and s["changes"][1]["account"] is None
    # 只写企微账号，不写工号
    assert "E002" not in text and "E001" not in text and "zhangsan" in text and "wangwu" in text


def _row(eid, name, account, frm, to, shadowed_by=None, shadowed_days=0, fully=False):
    return {"employeeId": eid, "employeeName": name, "weComAccount": account, "kind": "Close", "fromGroupName": "大小周考勤", "toGroupName": None,
            "from": frm, "to": to, "reason": "Excluded", "shadowedBy": shadowed_by, "shadowedDays": shadowed_days, "shadowedFully": fully}


def test_rows_fully_covered_by_the_roster_are_listed_apart_and_not_recalculated():
    plan = {"created": 0, "updated": 0, "closed": 3, "conflicts": [], "changes": [
        _row("e1", "甲", "jia", "2026-09-01", None, "Roster", 45, fully=True),
        _row("e2", "乙", "yi", "2026-09-01", "2026-09-30", 0, 12, fully=True),
        _row("e3", "丙", "bing", "2026-09-01", "2026-09-30", "Roster", 10)]}
    text, s = render_expansion(plan, PERIODS)
    main, _, shadowed = text.partition("这些人由")
    assert "bing" in main and "jia" not in main and "jia" in shadowed and "yi" in shadowed
    assert [(m["code"], m["employees"], m["days"]) for m in s["months"]["open"]] == [("2026-09", 1, 30)]
    assert [c["fullyShadowed"] for c in s["changes"]] == [True, True, False]
    assert s["changes"][0]["shadowedBy"] == "花名册" and s["changes"][1]["shadowedBy"] == "手工分配" and s["changes"][2]["shadowedDays"] == 10


def test_every_row_shadowed_means_no_recalculation():
    plan = {"created": 0, "updated": 0, "closed": 1, "conflicts": [], "changes": [_row("e1", "甲", "jia", "2026-09-01", "2026-09-30", "Roster", 30, fully=True)]}
    _, s = render_expansion(plan, PERIODS)
    assert s["needsRecalculation"] is False and s["months"]["open"] == []


def test_only_the_backend_flag_decides_a_row_is_fully_shadowed():
    # 行上显示的区间不一定是改动的日子（关掉的行显示的是留下的那段），天数与区间对得上也不能自己推断
    plan = {"created": 0, "updated": 0, "closed": 1, "conflicts": [], "changes": [_row("e1", "甲", "jia", "2026-09-01", "2026-09-30", "Roster", 30)]}
    text, s = render_expansion(plan, PERIODS)
    assert "这些人由" not in text and s["changes"][0]["fullyShadowed"] is False
    assert [m["code"] for m in s["months"]["open"]] == ["2026-09"]
