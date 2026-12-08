import httpx
import respx

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import find_employee

BASE = "http://host:8080"


def employee(id_, name, account, *paths, status=0):
    return {
        "id": id_, "name": name, "status": status,
        "externalIds": [{"provider": 0, "value": account}],
        "departments": [{"departmentId": f"d{i}", "path": ["公司", *p]} for i, p in enumerate(paths)],
    }


def mock_common(employees, tags=None, schedule=None, group=None):
    respx.get(f"{BASE}/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": employees, "totalCount": len(employees)}))
    respx.get(f"{BASE}/api/attendance/employee-tags/by-employees").mock(return_value=httpx.Response(200, json={"items": tags or []}))
    respx.get(f"{BASE}/api/attendance/schedules/resolve").mock(return_value=httpx.Response(200, json=schedule) if schedule else httpx.Response(204))
    if group:
        respx.get(f"{BASE}/api/attendance/attendance-groups/{group['id']}").mock(return_value=httpx.Response(200, json=group))


@respx.mock
async def test_single_hit_gives_four_parts_with_all_departments_and_tags():
    mock_common(
        [employee("e1", "张三", "zhangsan", ["研发中心", "DQA部"], ["检测中心"])],
        tags=[{"employeeId": "e1", "tags": [{"tagId": "t1", "name": "夜班组", "named": True}]}],
        schedule={"employeeId": "e1", "attendanceGroupId": "g1", "assignmentSource": 3},
        group={"id": "g1", "name": "大小周考勤"},
    )

    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "zhangsan"})

    assert outcome.is_error is False
    assert outcome.structured["outcome"] == "found"
    hit = outcome.structured["candidates"][0]
    assert hit["account"] == "zhangsan"
    assert hit["departments"] == ["研发中心/DQA部", "检测中心"]
    assert hit["attendanceGroup"] == "大小周考勤" and hit["assignmentSource"] == "标签规则"
    assert hit["tags"] == ["夜班组"]
    assert "① 回显" in outcome.text and "② 结论" in outcome.text and "③ 依据" in outcome.text and "④ 下一步" in outcome.text


@respx.mock
async def test_roster_source_is_named_in_both_numeric_and_text_form():
    for value in (4, "Roster"):
        respx.reset()
        mock_common([employee("e1", "张三", "zhangsan", ["研发中心"])],
                    schedule={"employeeId": "e1", "attendanceGroupId": "g1", "assignmentSource": value},
                    group={"id": "g1", "name": "大小周考勤"})

        outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "zhangsan"})

        assert outcome.structured["candidates"][0]["assignmentSource"] == "花名册"
        assert "来源是花名册" in outcome.text


@respx.mock
async def test_exact_account_match_wins_over_a_prefix_hit():
    mock_common([employee("e1", "张三", "zhangsan", ["研发中心"]), employee("e2", "张三丰", "zhangsan2", ["生产部"])])

    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "zhangsan"})

    assert outcome.structured["outcome"] == "found"
    assert outcome.structured["candidates"][0]["account"] == "zhangsan"


@respx.mock
async def test_multiple_hits_list_everyone_and_stop():
    mock_common([employee("e1", "李明", "liming1", ["生产部"]), employee("e2", "李明", "liming2", ["检测中心"])])

    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "李明"})

    assert outcome.structured["outcome"] == "multiple"
    assert [c["account"] for c in outcome.structured["candidates"]] == ["liming1", "liming2"]
    assert "liming1" in outcome.text and "liming2" in outcome.text


@respx.mock
async def test_no_hit_says_so_and_points_at_the_roster():
    mock_common([])

    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "不存在的人"})

    assert outcome.structured["outcome"] == "none"
    assert "没有找到" in outcome.text


@respx.mock
async def test_no_schedule_today_is_said_plainly():
    mock_common([employee("e1", "王五", "wangwu", ["生产部"])])

    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "wangwu"})

    assert outcome.structured["candidates"][0]["attendanceGroup"] is None
    assert "今天没有生效的考勤组分配" in outcome.text


@respx.mock
async def test_left_employee_fallback_when_include_left_not_given_at_all():
    # 在职里查不到，回落到离职库存；不追问 HR「那离职的呢」，直接查了并标出来
    def handler(request):
        if "Status" in request.url.params:
            return httpx.Response(200, json={"items": [], "totalCount": 0})
        return httpx.Response(200, json={"items": [employee("e9", "赵六", "zhaoliu", ["生产部"], status=1)], "totalCount": 1})

    respx.get(f"{BASE}/api/attendance/employees").mock(side_effect=handler)
    respx.get(f"{BASE}/api/attendance/employee-tags/by-employees").mock(return_value=httpx.Response(200, json={"items": []}))
    respx.get(f"{BASE}/api/attendance/schedules/resolve").mock(return_value=httpx.Response(204))

    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "赵六"})

    assert outcome.structured["outcome"] == "found"
    assert outcome.structured["searchedLeft"] is True
    assert outcome.structured["candidates"][0]["left"] is True
    assert "已离职" in outcome.text


@respx.mock
async def test_explicit_include_left_false_does_not_fall_back_and_keeps_todays_wording():
    # 显式传 include_left（哪怕是 False）就是今天的行为：零命中就是零命中，不回落、不提「已离职」
    respx.get(f"{BASE}/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))

    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "赵六", "include_left": False})

    assert outcome.structured["outcome"] == "none"
    assert outcome.structured["searchedLeft"] is False
    assert "离职员工没有查" in outcome.text


@respx.mock
async def test_explicit_include_left_true_finds_a_left_employee_without_the_fallback_wording():
    mock_common([employee("e9", "赵六", "zhaoliu", ["生产部"], status=1)])

    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "赵六", "include_left": True})

    assert outcome.structured["outcome"] == "found"
    assert outcome.structured["searchedLeft"] is False
    assert "left" not in outcome.structured["candidates"][0]
    assert "已离职" not in outcome.text


@respx.mock
async def test_backend_error_becomes_tool_error_without_codes():
    respx.get(f"{BASE}/api/attendance/employees").mock(
        return_value=httpx.Response(400, json={"error": {"code": "Attendance:010999", "message": "查询条件不合法"}})
    )

    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "x"})

    assert outcome.is_error is True
    assert "查询条件不合法" in outcome.text and "010999" not in outcome.text


def bound_employee(source, matched_name=None):
    e = employee("e1", "张三", "zhangsan", ["研发中心"])
    e["externalIds"][0].update({"bindingSource": source, "matchedName": matched_name, "boundAt": "2026-09-29T08:30:00Z"})
    return e


@respx.mock
async def test_account_binding_source_is_shown_only_when_the_backend_gives_it():
    mock_common([bound_employee(1, "张三")])
    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "zhangsan"})
    assert outcome.structured["candidates"][0]["accountBinding"] == {"source": "按姓名自动绑定", "matchedName": "张三", "boundAt": "2026-09-29"}

    respx.reset()
    mock_common([employee("e1", "张三", "zhangsan", ["研发中心"])])
    outcome = await find_employee.run(HrcApi(BASE), "tok", {"query": "zhangsan"})
    assert outcome.structured["candidates"][0]["accountBinding"] is None
    assert "企微账号来源" not in outcome.text
