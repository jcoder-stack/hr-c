import json
import re

import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.knowledge import KnowledgeBase
from hrc_mcp.tools import explain_metric_gap
from .fixtures import BASE, DAY_03, VIEW, mock_employee


def _wire(mock_api, knowledge_dir):
    explain_metric_gap.KNOWLEDGE = KnowledgeBase.load(knowledge_dir)
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=VIEW))


async def test_known_difference_with_formula_and_feedback(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir)

    out = await explain_metric_gap.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08", "metric": "实际出勤", "their_value": 21, "their_source": "企微月报"})

    t = out.text
    assert out.is_error is False
    assert "已核算 20 天" in t
    assert "以我们为准" in t
    assert "D430" not in t and "R901" not in t
    assert "这条结论如果和你的理解不符" in t
    s = out.structured
    assert len(s["matches"]["explains"]) == 1 and not re.search(r"\bR\d+\b", json.dumps(s, ensure_ascii=False))
    assert all("id" not in e for e in s["entries"]) and "R901" not in "".join(s["matches"]["explains"])
    assert s["diff"] == -2.5 and s["direction"] == "系统低"


async def test_unit_conversion_and_contradicting_direction(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir)

    out = await explain_metric_gap.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08", "metric": "LateMinutes", "their_value": 0, "their_unit": "小时"})
    assert out.structured["diff"] == 0 and out.structured["matches"]["explains"] == []

    # 我们旷工 570 分、对方 600 分 → 系统低，已修复的缺陷条目只带一句
    out = await explain_metric_gap.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08", "metric": "旷工", "their_value": 10, "their_unit": "小时"})
    t = out.text
    assert out.structured["direction"] == "系统低" and len(out.structured["matches"]["fixed"]) == 1
    assert "曾有代码缺陷" in t and "PR #157" not in t
    assert "没有仍在生效的已知差异条目" in t


async def test_metric_without_entries_says_so_but_still_explains_ours(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir)

    out = await explain_metric_gap.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08", "metric": "请假时长", "their_value": 12})

    t = out.text
    assert "这个指标没有已知差异条目" in t and "我不能替你归因" in t
    assert out.structured["diff"] == -4
    assert "这条结论如果和你的理解不符" not in t  # 没引用条目就不需要反馈句
    assert out.structured["matches"] == {"explains": [], "contradicts": [], "fixed": []}


async def test_bad_metric_or_unit_stops(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir)
    out = await _gap("加班", 1)
    assert out.is_error is True and "实际出勤" in out.text
    out = await _gap("实际出勤", 21, their_unit="小时")
    assert out.is_error is True and out.structured["outcome"] == "bad_unit"
    # 次数类与分钟类互相指路
    out = await _gap("早退次数", 30, their_unit="分钟")
    assert out.structured["outcome"] == "bad_unit" and "「早退」" in out.text
    out = await _gap("迟到", 3, their_unit="次")
    assert out.structured["outcome"] == "bad_unit" and "「迟到次数」" in out.text


async def test_day_status_needs_a_date_and_compares_words(mock_api, knowledge_dir):
    _wire(mock_api, knowledge_dir)
    out = await explain_metric_gap.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08", "metric": "当天结果", "their_value": "正常"})
    assert out.is_error is True and "date" in out.text
    out = await explain_metric_gap.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08", "metric": "当天结果", "their_value": "正常", "date": "2026-08-04"})
    assert out.is_error is False and "折算为旷工" in out.text


_CONFIRM = {"kind": 4, "status": 0, "detail": "确认无误：缺下班卡", "reason": "核对过打卡原始记录", "creatorName": "HR管理员",
            "creationTime": "2026-08-20T02:00:00Z", "revokedBy": None, "revokedReason": None}


def _wire_view(mock_api, knowledge_dir, day_date: str, **overrides):
    view = {**VIEW, "days": [{**d, **overrides} if d["date"] == day_date else d for d in VIEW["days"]]}
    explain_metric_gap.KNOWLEDGE = KnowledgeBase.load(knowledge_dir)
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=view))


async def _day_status(date: str):
    return await explain_metric_gap.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08", "metric": "当天结果", "their_value": "正常", "date": date})


async def test_day_status_confirmation_and_correction_priority(mock_api, knowledge_dir):
    _wire_view(mock_api, knowledge_dir, "2026-08-05", corrections=[_CONFIRM])
    conclusion = (await _day_status("2026-08-05")).text.split("② 结论")[1].split("③ 依据")[0]
    assert "HR 已确认无误" in conclusion and "判定成立" in conclusion

    reason = "判定已变化（确认时：缺下班卡；现在：早退 10 分钟），确认失效"
    _wire_view(mock_api, knowledge_dir, "2026-08-05", corrections=[{**_CONFIRM, "status": 1, "revokedReason": reason}])
    out = await _day_status("2026-08-05")
    assert reason in out.text and "已失效" in out.text and "判定成立" not in out.text

    # 已纠正的天不再称为确认无误
    exempt = {"kind": 3, "status": 0, "detail": "豁免当天判定", "reason": "系统故障"}
    _wire_view(mock_api, knowledge_dir, "2026-08-05", corrections=[_CONFIRM, exempt])
    assert "确认无误" not in (await _day_status("2026-08-05")).text


async def test_monthly_breakdown_marks_confirmed_days(mock_api, knowledge_dir):
    late_day = {**DAY_03, "lateMinutes": 20, "corrections": [_CONFIRM]}
    view = {**VIEW, "days": [late_day if d["date"] == "2026-08-03" else d for d in VIEW["days"]]}
    explain_metric_gap.KNOWLEDGE = KnowledgeBase.load(knowledge_dir)
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=view))

    out = await explain_metric_gap.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08", "metric": "迟到", "their_value": 0})

    assert "08-03 迟到 20 分（确认无误）" in out.text


MANUAL_SAYS = "这个人这个周期是人工核算，系统不算日结果，月报这一行不出数字，以 HR 人工核算表为准"
PRESUMED_SAYS = "这个人这个周期是全勤推定，工作日不看打卡、按全勤算，和企微的打卡数字没有可比性"


def _wire_mode(mock_api, knowledge_dir, mode, days=None):
    view = {**VIEW, "summary": {**VIEW["summary"], "settlementMode": mode}, "days": days if days is not None else VIEW["days"]}
    explain_metric_gap.KNOWLEDGE = KnowledgeBase.load(knowledge_dir)
    mock_employee(mock_api)
    mock_api.get("/api/attendance/periods/2026-08/employees/e1").mock(return_value=httpx.Response(200, json=view))


async def _gap(metric, value, **extra):
    return await explain_metric_gap.run(HrcApi(BASE), "tok", {"employee": "zhangsan", "period": "2026-08", "metric": metric, "their_value": value, **extra})


async def test_manual_not_comparable_any_metric(mock_api, knowledge_dir):
    _wire_mode(mock_api, knowledge_dir, 1)

    out = await _gap("请假时长", 12, their_source="企微月报")

    assert out.is_error is False
    assert out.structured["outcome"] == "not_comparable" and out.structured["settlementMode"] == "人工核算"
    assert MANUAL_SAYS in out.text.split("② 结论")[1].split("③ 依据")[0]
    assert not {"ours", "diff", "matches"} & out.structured.keys()


async def test_presumed_compares_leave_but_not_punch_metrics(mock_api, knowledge_dir):
    _wire_mode(mock_api, knowledge_dir, "PresumedPresent")

    out = await _gap("迟到次数", 2)
    assert out.structured["outcome"] == "not_comparable" and out.structured["settlementMode"] == "全勤推定"
    assert PRESUMED_SAYS in out.text.split("② 结论")[1].split("③ 依据")[0]
    assert "ours" not in out.structured

    out = await _gap("请假时长", 12)
    assert out.structured["outcome"] == "ok" and out.structured["diff"] == -4 and "全勤推定" not in out.text


async def test_system_with_presumed_days_compares_with_note(mock_api, knowledge_dir):
    presumed = [{**d, "settlementMode": 2} if d["date"] in ("2026-08-03", "2026-08-04", "2026-08-06") else d for d in VIEW["days"]]
    _wire_mode(mock_api, knowledge_dir, 0, presumed)

    out = await _gap("迟到次数", 2)

    # 08-06 是休息日，不算
    assert out.structured["outcome"] == "ok" and out.structured["presumedDays"] == 2
    assert out.structured["diff"] == -2 and "本周期有 2 天按全勤推定" in out.text

    out = await _gap("请假时长", 12)
    assert "全勤推定" not in out.text and "presumedDays" not in out.structured


async def test_day_status_manual_not_comparable(mock_api, knowledge_dir):
    _wire_mode(mock_api, knowledge_dir, 1)

    out = await _gap("当天结果", "正常", date="2026-08-04")

    assert out.structured["outcome"] == "not_comparable"
    assert MANUAL_SAYS in out.text and "旷工" not in out.text


async def test_day_status_presumed_keeps_existing_wording(mock_api, knowledge_dir):
    days = [{**d, "settlementMode": 2} if d["date"] == "2026-08-04" else d for d in VIEW["days"]]
    _wire_mode(mock_api, knowledge_dir, 0, days)

    out = await _gap("当天结果", "正常", date="2026-08-04")

    assert out.structured["outcome"] == "ok" and "presumedDays" not in out.structured
