import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.changes import resolve

BASE = "http://host:8080"


def emp(i, name, acct):
    return {"id": i, "name": name, "status": 0, "externalIds": [{"provider": 0, "value": acct}], "departments": []}


async def test_employee_prefers_exact_account_over_substring(mock_api):
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [emp("e1", "赵军", "zhaojun"), emp("e2", "赵军军", "zhaojunjun")], "totalCount": 2}))
    assert (await resolve.employee(HrcApi(BASE), "tok", "zhaojun"))["id"] == "e1"


async def test_ambiguous_name_raises(mock_api):
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [emp("e1", "李明", "a"), emp("e2", "李明", "b")], "totalCount": 2}))
    with pytest.raises(resolve.ResolveError) as err:
        await resolve.employee(HrcApi(BASE), "tok", "李明")
    assert "2 个人" in str(err.value) and "a" in str(err.value) and "b" in str(err.value)


async def test_department_matches_full_path_then_unique_leaf_else_suggests_paths(mock_api):
    depts = [{"id": "c", "name": "公司", "parentId": None}, {"id": "d1", "name": "研发中心", "parentId": "c"}, {"id": "d2", "name": "DQA部", "parentId": "d1"},
             {"id": "d3", "name": "检测中心", "parentId": "c"}, {"id": "x", "name": "行政部", "parentId": "c"}]
    depts += [{"id": f"p{i}", "name": f"生产{i}部", "parentId": "c"} for i in range(10)]
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": depts}))
    api = HrcApi(BASE)
    assert (await resolve.department(api, "tok", "研发中心/DQA部"))["id"] == "d2"
    assert (await resolve.department(api, "tok", "检测中心"))["id"] == "d3"
    with pytest.raises(resolve.ResolveError) as e:
        await resolve.department(api, "tok", "生产")
    msg = str(e.value)
    assert "生产0部" in msg and "生产7部" in msg and "生产8部" not in msg and "行政部" not in msg
    with pytest.raises(resolve.ResolveError, match="不存在"):
        await resolve.department(api, "tok", "不存在")


async def test_department_candidates_put_name_matches_before_path_only_matches(mock_api):
    depts = [{"id": "c", "name": "公司", "parentId": None}, {"id": "p", "name": "生产中心", "parentId": "c"}]
    depts += [{"id": f"k{i}", "name": f"车间{i}", "parentId": "p"} for i in range(10)]
    depts += [{"id": "n", "name": "生产计划", "parentId": "c"}]
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": depts}))
    with pytest.raises(resolve.ResolveError) as e:
        await resolve.department(HrcApi(BASE), "tok", "生产")
    msg = str(e.value)
    assert msg.index("生产中心") < msg.index("车间0") and msg.index("生产计划") < msg.index("车间0") and "车间7" not in msg


def test_unknown_name_lists_the_names_that_exist():
    items = [{"name": f"组{i}"} for i in range(32)]
    with pytest.raises(resolve.ResolveError) as e:
        resolve._unique(items, "考勤组", "不存在")
    msg = str(e.value)
    assert "组0" in msg and "组29" in msg and "组30" not in msg and "等 32 个" in msg


def _rule_world(mock_api, rules):
    mock_api.get("/api/attendance/assignment-rules").mock(return_value=httpx.Response(200, json={"items": rules, "totalCount": len(rules)}))
    mock_api.get("/api/attendance/attendance-groups").mock(return_value=httpx.Response(200, json={"items": [{"id": "g1", "name": "大小周考勤"}, {"id": "g2", "name": "标准考勤"}], "totalCount": 2}))
    mock_api.get("/api/attendance/employee-tags").mock(return_value=httpx.Response(200, json={"items": [{"id": "t1", "name": "三班倒"}], "totalCount": 1}))
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": [{"id": "c", "name": "公司", "parentId": None}, {"id": "d1", "name": "研发中心", "parentId": "c"}]}))


def _rule(i, gid="g1", eff="2026-01-01", exp=None, **kw):
    return {"id": i, "attendanceGroupId": gid, "departmentId": None, "tagId": "t1", "includeSubDepartments": False, "effectiveDate": eff, "expiryDate": exp, "priority": 0, **kw}


async def test_rule_by_description_same_target_and_group_is_ambiguous_then_effective_on_narrows(mock_api):
    _rule_world(mock_api, [_rule("r1", exp="2026-06-30"), _rule("r2", eff="2026-07-01")])
    api = HrcApi(BASE)
    with pytest.raises(resolve.RuleAmbiguous) as err:
        await resolve.rule_by_description(api, "tok", {"tag": "三班倒", "group": "大小周考勤"})
    assert [c["ruleId"] for c in err.value.candidates] == ["r1", "r2"] and err.value.candidates[0]["target"] == "标签「三班倒」"
    assert (await resolve.rule_by_description(api, "tok", {"tag": "三班倒", "group": "大小周考勤", "effective_on": "2026-08-01"}))["id"] == "r2"


async def test_rule_by_description_no_match_lists_existing_rules_on_the_target(mock_api):
    _rule_world(mock_api, [_rule("r1", gid="g2", includeSubDepartments=True, departmentId="d1", tagId=None)])
    with pytest.raises(resolve.ResolveError) as err:
        await resolve.rule_by_description(HrcApi(BASE), "tok", {"department": "研发中心", "group": "大小周考勤"})
    msg = str(err.value)
    assert "标准考勤" in msg and "2026-01-01 起" in msg and "含下级部门" in msg and not isinstance(err.value, resolve.RuleAmbiguous)
