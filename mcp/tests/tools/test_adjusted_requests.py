import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import adjusted_requests
from .fixtures import BASE
from ..schema_check import assert_matches_output_schema

CODE = "2026-09"
_URL = f"/api/attendance/periods/{CODE}/adjusted-requests"


def _item(account: str, date: str, rid: str, raw: int, effective: int, *reasons: int, kind: int = 0, leave_type: int | None = 2, name: str = "姓名不该出现",
          department: str = "生产部/一线", **adjustment) -> dict:
    return {"employeeId": f"id-{account}", "employeeName": name, "weComAccount": account, "departmentName": department,
            "date": f"{date}T00:00:00", "requestId": rid, "kind": kind, "leaveType": leave_type, "rawMinutes": raw, "effectiveMinutes": effective,
            "adjustment": {"reasons": list(reasons), "minimumMinutes": None, "roundingMinutes": None, "roundingMode": None, **adjustment},
            "requestDateFrom": f"{date}T00:00:00", "requestDateTo": f"{date}T00:00:00", "statedText": "30 分"}


def _page(items: list[dict], total: int | None = None) -> httpx.Response:
    return httpx.Response(200, json={"totalCount": len(items) if total is None else total, "items": items})


async def _run(**arguments):
    return await adjusted_requests.run(HrcApi(BASE), "tok", {"period": CODE, **arguments})


async def test_groups_by_person_and_counts_requests_days_and_reasons(mock_api):
    mock_api.get(_URL).mock(return_value=_page([
        _item("zhangsan", "2026-09-03", "r1", 30, 60, 1, minimumMinutes=60),
        _item("zhangsan", "2026-09-04", "r2", 65, 90, 0, roundingMinutes=30, roundingMode=0),
        _item("zhangsan", "2026-09-05", "r2", 65, 90, 0, roundingMinutes=30, roundingMode=0),
        _item("lisi", "2026-09-08", "r3", 20, 60, 1, minimumMinutes=60, kind=1, leave_type=None, department="研发中心")]))

    out = await _run()

    assert out.is_error is False
    assert "zhangsan" in out.text and "lisi" in out.text
    assert "姓名不该出现" not in out.text
    assert [g["account"] for g in out.structured["people"]] == ["lisi", "zhangsan"]
    assert out.structured["requestCount"] == 3 and out.structured["dayCount"] == 4
    assert out.structured["byReason"] == {"起步": 2, "取整": 1}


async def test_unconfigured_and_unexplained_are_counted_apart_without_guessing(mock_api):
    mock_api.get(_URL).mock(return_value=_page([
        _item("zhangsan", "2026-09-03", "r1", 30, 60, 3, kind=2, leave_type=None),
        _item("zhangsan", "2026-09-04", "r2", 30, 60, 4)]))

    out = await _run()

    assert out.structured["byReason"] == {"未配置口径": 1, "推不出原因": 1}


async def test_nothing_adjusted_says_so_naming_the_category(mock_api):
    mock_api.get(_URL).mock(return_value=_page([]))

    out = await _run()
    fragmented = await _run(category="时刻零碎")

    assert out.is_error is False and out.structured["requestCount"] == 0
    assert fragmented.structured["requestCount"] == 0 and "时刻零碎" in fragmented.text and fragmented.is_error is False


async def test_department_is_resolved_and_unknown_department_stops(mock_api):
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "d1", "name": "生产部", "parentId": None}, {"id": "d2", "name": "一线", "parentId": "d1"}], "totalCount": 2}))
    route = mock_api.get(_URL).mock(return_value=_page([_item("zhangsan", "2026-09-03", "r1", 30, 60, 1, minimumMinutes=60)]))

    await _run(department="生产部")

    params = route.calls.last.request.url.params
    assert params["DepartmentId"] == "d1" and params["IncludeSubDepartments"] == "true"

    calls = route.call_count
    unknown = await _run(department="不存在部")

    assert unknown.is_error is True and route.call_count == calls


async def test_pages_through_until_total_is_reached(mock_api, monkeypatch):
    monkeypatch.setattr(adjusted_requests, "_PAGE", 2)
    first = [_item("a", "2026-09-01", "r1", 30, 60, 1), _item("a", "2026-09-02", "r2", 30, 60, 1)]
    second = [_item("b", "2026-09-03", "r3", 30, 60, 1)]
    route = mock_api.get(_URL).mock(side_effect=[_page(first, 3), _page(second, 3)])

    out = await _run()

    assert route.call_count == 2
    assert [c.request.url.params["SkipCount"] for c in route.calls] == ["0", "2"]
    assert "2 人 3 张单" in out.text


async def test_missing_period_is_a_tool_error(mock_api):
    mock_api.get(_URL).mock(return_value=httpx.Response(404, json={"error": {"message": "不存在"}}))

    out = await _run()

    assert out.is_error is True and CODE in out.text and "Attendance:" not in out.text


async def test_fragmented_rows_are_listed_and_counted_with_zero_categories_left_out(mock_api):
    mock_api.get(_URL).mock(return_value=_page([
        _item("emp27", "2026-09-09", "r1", 59, 60, 6, 1, minimumMinutes=60, startLocal="09:00", endLocal="09:59"),
        _item("emp08", "2026-09-01", "r2", 67, 67, 6, startLocal="16:50", endLocal="18:00"),
        _item("emp08", "2026-09-02", "r3", 67, 67, 6)]))

    out = await _run()

    assert "取整" not in out.text.split("③ 依据")[0]
    assert "16:50–18:00" in out.text
    assert out.structured["byReason"] == {"时刻零碎": 3, "起步": 1}
    assert_matches_output_schema(adjusted_requests.SPEC, out)


async def test_contiguous_minimum_is_its_own_category_counted_once(mock_api):
    mock_api.get(_URL).mock(return_value=_page([_item("zhangsan", "2026-09-03", "r1", 30, 40, 5, 2, minimumMinutes=60, chainMinutes=50)]))

    out = await _run()

    assert out.structured["byReason"] == {"相连合算": 1}


async def test_category_is_mapped_to_the_backend_enum_and_unknown_stops(mock_api):
    route = mock_api.get(_URL).mock(return_value=_page([_item("zhangsan", "2026-09-03", "r1", 30, 60, 1, minimumMinutes=60)]))

    for category, sent in (("折算", "0"), ("时刻零碎", "1"), (None, None)):
        await (_run(category=category) if category else _run())
        assert route.calls.last.request.url.params.get("Category") == sent

    calls = route.call_count
    out = await _run(category="别的")

    assert out.is_error is True and "折算" in out.text and "时刻零碎" in out.text and route.call_count == calls


def test_description_sends_single_person_questions_elsewhere():
    assert "hrc_list_employee_records" in adjusted_requests.DESCRIPTION and "hrc_explain_day" in adjusted_requests.DESCRIPTION
