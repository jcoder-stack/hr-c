import json

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.changes import resolve, rules
from hrc_mcp.periods import parse_periods
from hrc_mcp.preview_store import PreviewStore
from hrc_mcp.tools import preview_change
from tests.changes.test_resolve import BASE, _rule, _rule_world

PERIODS = parse_periods([{"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0}])
PLAN = {"created": 0, "updated": 0, "closed": 0, "changes": [], "conflicts": []}


async def test_prioritise_resolves_both_descriptions(mock_api):
    _rule_world(mock_api, [_rule("r1"), _rule("r2", gid="g2")])
    route = mock_api.post("/api/attendance/assignment-rules/r1/prioritise/preview").mock(return_value=httpx.Response(200, json=PLAN))
    out = await rules.preview_prioritise(HrcApi(BASE), "tok", {"rule": {"tag": "三班倒", "group": "大小周考勤"}, "below": {"tag": "三班倒", "group": "标准考勤"}}, PERIODS)
    assert route.called and out.payload == {"ruleId": "r1", "belowRuleId": "r2"}


async def test_update_finds_rule_by_description_and_keeps_current_fields(mock_api):
    _rule_world(mock_api, [_rule("r1", priority=3)])
    route = mock_api.post("/api/attendance/assignment-rules/preview").mock(return_value=httpx.Response(200, json=PLAN))
    out = await rules.preview_update(HrcApi(BASE), "tok", {"rule": {"tag": "三班倒", "group": "大小周考勤"}, "expiry_date": "2026-12-31"}, PERIODS)
    sent = json.loads(route.calls[0].request.content)
    assert sent["id"] == "r1" and sent["priority"] == 3 and sent["expiryDate"] == "2026-12-31"
    assert out.payload["ruleId"] == "r1"


async def test_ambiguous_rule_stops_with_candidates_and_no_ids_in_text(mock_api):
    _rule_world(mock_api, [_rule("rule-aaa", exp="2026-06-30"), _rule("rule-bbb", eff="2026-07-01")])
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    preview_change.STORE = PreviewStore()
    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "assignment_rule_update", "params": {"rule": {"tag": "三班倒", "group": "大小周考勤"}, "priority": 5}})
    assert out.is_error and out.structured["outcome"] == "multiple_rules"
    assert [c["ruleId"] for c in out.structured["candidates"]] == ["rule-aaa", "rule-bbb"]
    assert "rule-aaa" not in out.text and "rule.effective_on" in out.text and "rule_id" not in out.text and "ruleId" not in out.text

    # 被压在下面的那条有歧义时，说清是哪一边
    _rule_world(mock_api, [_rule("r1"), _rule("r2", gid="g2", exp="2026-06-30"), _rule("r3", gid="g2", eff="2026-07-01")])
    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "assignment_rule_prioritise", "params": {"rule": {"tag": "三班倒", "group": "大小周考勤"}, "below": {"tag": "三班倒", "group": "标准考勤"}}})
    assert out.structured["outcome"] == "multiple_rules" and out.structured["field"] == "below"
    assert "below.effective_on" in out.text and "rule_id" not in out.text


DESC = {"tag": "三班倒", "group": "大小周考勤"}


def _people(mock_api, emps):
    def reply(request):
        q = request.url.params.get("Filter", "")
        hits = [e for e in emps if q in e["name"] or q == e.get("account")]
        return httpx.Response(200, json={"items": hits, "totalCount": len(hits)})
    mock_api.get("/api/attendance/employees").mock(side_effect=reply)


def _member(i, name): return {"employeeId": i, "employeeName": name}


def _exclusion_world(mock_api, excluded, assigned, extra_excluded_members=None):
    _rule_world(mock_api, [_rule("r1", excludedEmployeeIds=excluded)])
    _people(mock_api, [{"id": "e1", "name": "甲"}, {"id": "e2", "name": "乙"}, {"id": "e3", "name": "丙"}, {"id": "e9", "name": "外人"}, {"id": "e4", "name": "丁"}, {"id": "e5", "name": "丁"}])
    mock_api.get("/api/attendance/assignment-rules/r1/members").mock(return_value=httpx.Response(200, json={
        "assigned": [_member(i, n) for i, n in assigned], "excluded": [_member(i, n) for i, n in (extra_excluded_members or [])], "overriddenByManual": []}))
    return mock_api.post("/api/attendance/assignment-rules/preview").mock(return_value=httpx.Response(200, json=PLAN))


async def test_exclude_adds_to_current_exclusions_and_lists_already_excluded_without_blocking(mock_api):
    route = _exclusion_world(mock_api, ["e1", "e2"], [("e3", "丙")], [("e1", "甲"), ("e2", "乙")])
    out = await rules.preview_exclude(HrcApi(BASE), "tok", {"rule": DESC, "employees": ["甲", "乙", "丙"]}, PERIODS)
    sent = json.loads(route.calls[0].request.content)
    assert sent["id"] == "r1" and sent["excludedEmployeeIds"] == ["e1", "e2", "e3"] and sent["attendanceGroupId"] == "g1"
    assert not out.blocked and "甲、乙" in out.text_summary
    assert out.payload["ruleId"] == "r1" and out.payload["excludedEmployeeIds"] == ["e1", "e2", "e3"]


async def test_exclude_people_outside_the_rule_are_all_listed_and_block(mock_api):
    _exclusion_world(mock_api, [], [("e3", "丙")])
    out = await rules.preview_exclude(HrcApi(BASE), "tok", {"rule": DESC, "employees": ["外人", "甲", "丙"]}, PERIODS)
    assert out.blocked and out.structured["outsideRule"] == ["外人", "甲"] and "外人、甲" in out.text_summary


async def test_include_removes_from_exclusions_and_notes_people_not_excluded(mock_api):
    route = _exclusion_world(mock_api, ["e1", "e2"], [("e3", "丙")], [("e1", "甲"), ("e2", "乙")])
    out = await rules.preview_include(HrcApi(BASE), "tok", {"rule": DESC, "employees": ["甲", "丙"]}, PERIODS)
    assert json.loads(route.calls[0].request.content)["excludedEmployeeIds"] == ["e2"]
    assert not out.blocked and "丙" in out.text_summary and out.payload["excludedEmployeeIds"] == ["e2"]


async def test_exclude_same_name_stops_the_whole_preview(mock_api):
    _exclusion_world(mock_api, [], [("e3", "丙")])
    with pytest.raises(resolve.ResolveError):
        await rules.preview_exclude(HrcApi(BASE), "tok", {"rule": DESC, "employees": ["丙", "丁"]}, PERIODS)


async def test_exclude_on_a_rule_not_yet_in_effect_is_not_blocked_and_says_why(mock_api):
    _rule_world(mock_api, [_rule("r1", eff="2999-01-01")])
    _people(mock_api, [{"id": "e1", "name": "甲"}])
    mock_api.get("/api/attendance/assignment-rules/r1/members").mock(return_value=httpx.Response(200, json={"assigned": [], "excluded": [], "overriddenByManual": []}))
    mock_api.post("/api/attendance/assignment-rules/preview").mock(return_value=httpx.Response(200, json=PLAN))
    out = await rules.preview_exclude(HrcApi(BASE), "tok", {"rule": DESC, "employees": ["甲"]}, PERIODS)
    assert not out.blocked and out.payload["excludedEmployeeIds"] == ["e1"]


async def test_same_person_named_twice_is_excluded_once(mock_api):
    _exclusion_world(mock_api, [], [("e1", "甲")])
    _people(mock_api, [{"id": "e1", "name": "甲", "account": "jia"}])
    out = await rules.preview_exclude(HrcApi(BASE), "tok", {"rule": DESC, "employees": ["甲", "jia"]}, PERIODS)
    assert out.payload["excludedEmployeeIds"] == ["e1"]


async def test_follow_up_preview_with_a_chosen_rule_id_keeps_the_id_out_of_the_text(mock_api):
    rid = "3fa85f64-5717-4562-b3fc-2c963f66afa6"
    _rule_world(mock_api, [])
    mock_api.get(f"/api/attendance/assignment-rules/{rid}").mock(return_value=httpx.Response(200, json=_rule(rid)))
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    mock_api.post("/api/attendance/assignment-rules/preview").mock(return_value=httpx.Response(200, json=PLAN))
    preview_change.STORE = PreviewStore()
    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "assignment_rule_update", "params": {"rule": {"rule_id": rid}, "priority": 5}})
    assert out.structured["outcome"] == "previewed" and rid not in out.text


async def test_prioritising_a_rule_below_itself_stops_without_ids(mock_api):
    _rule_world(mock_api, [_rule("r1")])
    desc = {"tag": "三班倒", "group": "大小周考勤"}
    with pytest.raises(resolve.ResolveError) as err:
        await rules.preview_prioritise(HrcApi(BASE), "tok", {"rule": desc, "below": desc}, PERIODS)
    assert "同一条规则" in str(err.value)


def _shadow_plan(*rows):
    return {"created": 0, "updated": 0, "closed": len(rows), "conflicts": [], "changes": [
        {"employeeId": eid, "employeeName": name, "weComAccount": None, "kind": "Close", "fromGroupName": "大小周考勤", "toGroupName": None,
         "from": "2026-09-01", "to": "2026-09-30", "reason": "Excluded", "shadowedBy": by, "shadowedDays": days, "shadowedFully": bool(by) and days == 30} for eid, name, by, days in rows]}


async def test_exclude_stops_only_when_everyone_named_is_decided_by_the_roster_or_manual(mock_api):
    route = _exclusion_world(mock_api, [], [("e1", "甲"), ("e2", "乙")])
    route.mock(return_value=httpx.Response(200, json=_shadow_plan(("e1", "甲", "Roster", 30), ("e2", "乙", "Manual", 30))))
    out = await rules.preview_exclude(HrcApi(BASE), "tok", {"rule": DESC, "employees": ["甲", "乙"]}, PERIODS)
    assert out.blocked and out.block_reason == "refused" and out.payload == {}
    assert "花名册" in out.refuse_next and "手工分配" in out.refuse_next

    route.mock(return_value=httpx.Response(200, json=_shadow_plan(("e1", "甲", "Roster", 30), ("e2", "乙", None, 0))))
    out = await rules.preview_exclude(HrcApi(BASE), "tok", {"rule": DESC, "employees": ["甲", "乙"]}, PERIODS)
    assert not out.blocked and out.payload["excludedEmployeeIds"] == ["e1", "e2"]


def _closing_plan(*rows):
    """rows: (eid, name, kind, toGroup, shadowedFully)"""
    return {"created": 0, "updated": 0, "closed": len(rows), "conflicts": [], "changes": [
        {"employeeId": eid, "employeeName": name, "weComAccount": None, "kind": kind, "fromGroupName": "大小周考勤", "toGroupName": to,
         "from": "2026-09-01", "to": "2026-09-30", "reason": "Excluded", "shadowedFully": full} for eid, name, kind, to, full in rows]}


async def test_exclude_says_where_the_excluded_people_end_up_and_leaves_shadowed_ones_out(mock_api):
    route = _exclusion_world(mock_api, [], [("e1", "甲"), ("e2", "乙"), ("e3", "丙")])
    route.mock(return_value=httpx.Response(200, json=_closing_plan(
        ("e1", "甲", "Close", None, False), ("e1", "甲", "Create", "标准考勤", False),
        ("e2", "乙", "Close", None, False), ("e3", "丙", "Close", None, True))))
    out = await rules.preview_exclude(HrcApi(BASE), "tok", {"rule": DESC, "employees": ["甲", "乙", "丙"]}, PERIODS)
    assert "标准考勤 组 1 人" in out.text_summary and "没有考勤组 1 人" in out.text_summary


async def test_exclude_with_nobody_to_change_ends_without_a_token_or_recalculation(mock_api):
    _exclusion_world(mock_api, ["e1"], [], [("e1", "甲")])
    mock_api.get("/api/attendance/periods").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))
    preview_change.STORE = PreviewStore()
    out = await preview_change.run(HrcApi(BASE), "tok", {"change_kind": "assignment_rule_exclude", "params": {"rule": DESC, "employees": ["甲"]}})
    assert out.structured["outcome"] == "unchanged" and "previewToken" not in out.structured and not out.is_error
    assert "hrc_recalculate" not in out.text and "hrc_apply_change" not in out.text


async def test_prioritise_across_tag_and_department_rules_explains_instead_of_calling_the_backend(mock_api):
    # 后端对跨类排序报「人群必须来自一个部门或一个标签」，模型会以为后端坏了；跨类本来就按来源择一，事先讲清
    _rule_world(mock_api, [_rule("r1"), _rule("r2", gid="g2", tagId=None, departmentId="d1")])
    route = mock_api.post("/api/attendance/assignment-rules/r1/prioritise/preview")
    with pytest.raises(resolve.ResolveError) as err:
        await rules.preview_prioritise(HrcApi(BASE), "tok", {"rule": {"tag": "三班倒", "group": "大小周考勤"}, "below": {"department": "研发中心", "group": "标准考勤"}}, PERIODS)
    assert not route.called
    assert "标签规则优先于部门规则" in str(err.value)
