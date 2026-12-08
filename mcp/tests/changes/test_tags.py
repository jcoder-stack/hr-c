import json

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.changes import resolve, tags
from hrc_mcp.periods import parse_periods

BASE = "http://host:8080"
PERIODS = parse_periods([{"code": "2026-09", "dateFrom": "2026-09-01", "dateTo": "2026-09-30", "status": 0, "summarizedAtUtc": None, "summarizedEmployees": 0}])
PLAN = {"created": 0, "updated": 0, "closed": 0, "changes": [], "conflicts": []}
EMPLOYEES = {"zhangsan": "e1", "lisi": "e2", "wangwu": "e3"}
NAMES = {"zhangsan": "张三", "lisi": "李四", "wangwu": "王五"}


def _employee_lookup(request):
    q = request.url.params.get("Filter") or request.url.params.get("filter") or ""
    hits = [{"id": EMPLOYEES[a], "name": NAMES[a], "status": 0, "externalIds": [{"provider": 0, "value": a}], "departments": []} for a in EMPLOYEES if q in (a, NAMES[a])]
    return httpx.Response(200, json={"items": hits, "totalCount": len(hits)})


def _world(mock_api, rows):
    mock_api.get("/api/attendance/employee-tags").mock(return_value=httpx.Response(200, json={"items": [{"id": "t1", "name": "三班倒"}], "totalCount": 1}))
    mock_api.get("/api/attendance/employees").mock(side_effect=_employee_lookup)
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": [{"id": "c", "name": "公司", "parentId": None}, {"id": "d1", "name": "研发中心", "parentId": "c"}]}))
    mock_api.get("/api/attendance/employee-tags/t1/members").mock(return_value=httpx.Response(200, json={"rows": rows}))


async def test_two_people_go_out_in_one_preview_request(mock_api):
    _world(mock_api, [{"id": "m1", "employeeId": "e1"}, {"id": "m2", "employeeId": "e2"}, {"id": "m3", "employeeId": "e3"}])
    route = mock_api.post("/api/attendance/employee-tags/t1/members/remove/preview").mock(return_value=httpx.Response(200, json=PLAN))
    out = await tags.preview_remove_member(HrcApi(BASE), "tok", {"tag": "三班倒", "employees": ["zhangsan", "lisi"]}, PERIODS)
    assert route.call_count == 1 and json.loads(route.calls[0].request.content) == {"memberIds": ["m1", "m2"]}
    assert out.payload == {"tagId": "t1", "memberIds": ["m1", "m2"]} and not out.blocked


async def test_department_with_several_member_rows_brings_all_of_them(mock_api):
    _world(mock_api, [{"id": "m1", "departmentId": "d1"}, {"id": "m2", "departmentId": "d1"}, {"id": "m3", "employeeId": "e3"}])
    route = mock_api.post("/api/attendance/employee-tags/t1/members/remove/preview").mock(return_value=httpx.Response(200, json=PLAN))
    out = await tags.preview_remove_member(HrcApi(BASE), "tok", {"tag": "三班倒", "departments": ["研发中心"], "employees": ["wangwu"]}, PERIODS)
    assert json.loads(route.calls[0].request.content) == {"memberIds": ["m3", "m1", "m2"]}
    assert out.payload["memberIds"] == ["m3", "m1", "m2"]


async def test_non_direct_members_are_all_listed_and_block_without_calling_backend(mock_api):
    _world(mock_api, [{"id": "m1", "employeeId": "e1"}])
    route = mock_api.post("/api/attendance/employee-tags/t1/members/remove/preview").mock(return_value=httpx.Response(200, json=PLAN))
    out = await tags.preview_remove_member(HrcApi(BASE), "tok", {"tag": "三班倒", "employees": ["zhangsan", "lisi", "wangwu"], "departments": ["研发中心"]}, PERIODS)
    assert out.blocked and out.block_reason == "refused" and route.call_count == 0
    assert "李四" in out.text_summary and "王五" in out.text_summary and "研发中心" in out.text_summary


async def test_same_name_employee_stops_the_whole_preview_without_calling_backend(mock_api):
    _world(mock_api, [{"id": "m1", "employeeId": "e1"}])
    mock_api.get("/api/attendance/employees").mock(side_effect=lambda r: httpx.Response(200, json={"items": [
        {"id": "e1", "name": "张三", "status": 0, "externalIds": [{"provider": 0, "value": "zhangsan"}], "departments": []},
        {"id": "e9", "name": "张三", "status": 0, "externalIds": [{"provider": 0, "value": "zhangsan2"}], "departments": []}], "totalCount": 2}))
    route = mock_api.post("/api/attendance/employee-tags/t1/members/remove/preview").mock(return_value=httpx.Response(200, json=PLAN))
    with pytest.raises(resolve.ResolveError) as err:
        await tags.preview_remove_member(HrcApi(BASE), "tok", {"tag": "三班倒", "employees": ["张三", "lisi"]}, PERIODS)
    assert "2 个人" in str(err.value) and route.call_count == 0


def _world_with_emp_departments(mock_api, rows, emp_departments, tag_rows_depts=()):
    _world(mock_api, rows)
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "e1", "name": "张三", "status": 0, "externalIds": [{"provider": 0, "value": "zhangsan"}], "departments": [{"departmentId": d} for d in emp_departments]}], "totalCount": 1}))


async def test_refusal_names_the_department_row_that_brings_the_person_in(mock_api):
    _world_with_emp_departments(mock_api, [{"id": "m1", "departmentId": "c", "includeSubDepartments": True}], ["d1"])
    out = await tags.preview_remove_member(HrcApi(BASE), "tok", {"tag": "三班倒", "employees": ["zhangsan"]}, PERIODS)
    assert out.blocked and "部门行「公司」" in out.text_summary
