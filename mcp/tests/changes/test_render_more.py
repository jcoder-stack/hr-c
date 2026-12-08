from hrc_mcp.changes.render import render_batch, render_config_impact, render_termination
from hrc_mcp.periods import parse_periods

PERIODS = parse_periods([
    {"code": "2026-08", "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "status": 1, "summarizedAtUtc": None, "summarizedEmployees": 0},
    {"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0}])


def test_batch_lists_every_bucket_and_flags_rejections():
    plan = {"create": [{"employeeId": "e1", "employeeName": "张三", "employeeNo": "E001", "weComAccount": "zhangsan", "attendanceGroupName": "大小周考勤", "effectiveDate": "2026-09-10", "expiryDate": None}],
            "truncateManual": [], "deleteManual": [], "postponeManual": [], "splitManual": [],
            "overrideRule": [{"employeeId": "e1", "employeeName": "张三", "employeeNo": "E001", "weComAccount": "zhangsan", "attendanceGroupName": "产品A考勤", "ruleId": "r1", "effectiveDate": "2026-07-01", "expiryDate": None}],
            "overrideRuleEmployeeCount": 1, "rejected": []}
    text, s = render_batch(plan, PERIODS)
    assert s["rejected"] == [] and s["overrideRuleEmployeeCount"] == 1 and [m["code"] for m in s["months"]["open"]] == ["2026-09"]
    assert "规则 1 人" in text and "zhangsan" in text and "E001" not in text
    text2, s2 = render_batch({**plan, "create": [], "rejected": [{"employeeId": "e2", "employeeName": "李四", "employeeNo": "E002", "attendanceGroupName": "x", "effectiveDate": "2026-09-01", "expiryDate": None}]}, PERIODS)
    assert s2["rejected"] and "这一批不会被执行" in text2 and "E002" not in text2 and s2["rejected"][0]["account"] is None
    # 花名册分配没有规则 Id；说成「规则分配」会误导 HR 去改规则
    roster = {**plan, "overrideRule": [{**plan["overrideRule"][0], "ruleId": None}]}
    text3, _ = render_batch(roster, PERIODS)
    assert "花名册 1 人" in text3 and "规则分配" not in text3


def test_config_impact_says_no_recalc_when_nothing_changes_the_verdict():
    text, s = render_config_impact({"changedFields": [], "days": 0, "employees": 0, "from": None, "to": None}, PERIODS, "考勤组「大小周考勤」")
    assert s["needsRecalculation"] is False and "不影响判定" in text
    text, s = render_config_impact({"changedFields": ["LateAbsenceGraceMinutes"], "days": 1243, "employees": 87, "from": "2026-08-15", "to": "2026-09-22"}, PERIODS, "考勤组「大小周考勤」")
    assert s["needsRecalculation"] is True and "87 人" in text and "1243 天" in text
    assert "LateAbsenceGraceMinutes" not in text and s["changedFields"] == ["LateAbsenceGraceMinutes"]
    # 提交本身不改已算好的数字，不能写成「会改写」让人以为提交即生效
    assert "提交后重算才会变" in text and "会改写" not in text


def test_config_impact_says_no_recalc_when_changed_fields_touch_zero_days():
    text, s = render_config_impact({"changedFields": ["MakeupDeadlineHours"], "days": 0, "employees": 0, "from": None, "to": None}, PERIODS, "考勤组「大小周考勤」")
    assert s["needsRecalculation"] is False
    assert s["months"] == {"open": [], "closed": []}
    assert "MakeupDeadlineHours" not in text and s["changedFields"] == ["MakeupDeadlineHours"]
    assert "None" not in text


def test_termination_is_a_report_with_closed_periods_made_loud():
    text, s = render_termination({"schedulesRemoved": 12, "absentDaysCleared": 3, "closedDays": 20, "closedPeriodCodes": ["2026-08"]},
                                 {"name": "张三", "account": "zhangsan", "departments": ["研发中心/平台组"]}, "2026-09-11")
    assert s["closedPeriodCodes"] == ["2026-08"] and "2026-09-11" in text and "2026-08" in text
