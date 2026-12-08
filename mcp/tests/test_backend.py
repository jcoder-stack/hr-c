import json

import httpx
import pytest
import respx

from hrc_mcp.backend import BackendError, Forbidden, HrcApi, Unauthorized

BASE = "http://host:8080"


@pytest.fixture
def api():
    return HrcApi(BASE)


@respx.mock
async def test_tags_by_employees_repeats_the_query_key_and_indexes_by_employee(api):
    route = respx.get(f"{BASE}/api/attendance/employee-tags/by-employees").mock(
        return_value=httpx.Response(200, json={"items": [{"employeeId": "e1", "tags": [{"tagId": "t", "name": "夜班", "named": True}]}]})
    )

    tags = await api.tags_by_employees("tok", ["e1", "e2"])

    assert tags == {"e1": [{"tagId": "t", "name": "夜班", "named": True}]}
    assert route.calls.last.request.url.params.get_list("EmployeeIds") == ["e1", "e2"]


@respx.mock
async def test_resolve_schedule_returns_none_for_empty_body(api):
    respx.get(f"{BASE}/api/attendance/schedules/resolve").mock(return_value=httpx.Response(204))

    assert await api.resolve_schedule("tok", "e1", "2026-09-26") is None


@respx.mock
async def test_abp_errors_become_backend_errors(api):
    respx.get(f"{BASE}/api/attendance/attendance-groups/g1").mock(
        return_value=httpx.Response(403, json={"error": {"code": "Volo.Authorization:010001", "message": "无权限"}})
    )
    respx.get(f"{BASE}/api/attendance/attendance-groups/g2").mock(return_value=httpx.Response(401))
    respx.get(f"{BASE}/api/attendance/attendance-groups/g3").mock(
        return_value=httpx.Response(400, json={"error": {"code": "Attendance:010310", "message": "标签仍在使用"}})
    )

    with pytest.raises(Forbidden):
        await api.get_group("tok", "g1")
    with pytest.raises(Unauthorized):
        await api.get_group("tok", "g2")
    with pytest.raises(BackendError) as err:
        await api.get_group("tok", "g3")
    assert err.value.code == "Attendance:010310" and err.value.message == "标签仍在使用"


@respx.mock
async def test_client_never_carries_cookies_between_requests(api):
    respx.get(f"{BASE}/api/abp/application-configuration").mock(return_value=httpx.Response(200, json={"auth": {"grantedPolicies": {}}}, headers={"set-cookie": "XSRF-TOKEN=abc; path=/"}))
    route = respx.post(f"{BASE}/api/attendance/periods/2026-09/summarize").mock(return_value=httpx.Response(200, json={"employees": 1, "changed": 0, "uncalculatedDays": 0}))

    await api.application_configuration("tok")
    await api.summarize_period("tok", "2026-09")

    assert "cookie" not in {k.lower() for k in route.calls.last.request.headers.keys()}


@respx.mock
async def test_redirect_is_a_backend_error_not_an_empty_success(api):
    respx.post(f"{BASE}/api/attendance/periods/2026-09/summarize").mock(return_value=httpx.Response(302, headers={"location": "/Error?httpStatusCode=400"}))
    with pytest.raises(BackendError):
        await api.summarize_period("tok", "2026-09")


@respx.mock
async def test_fetch_file_parses_star_filename(api):
    respx.get(f"{BASE}/api/attendance/periods/2026-08/export").mock(return_value=httpx.Response(
        200, content=b"PK\x03\x04fake",
        headers={"content-type": "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                 "content-disposition": "attachment; filename=fallback.xlsx; filename*=UTF-8''%E5%B7%A5%E8%B5%84%E8%A1%A8.xlsx"}))

    file = await api.fetch_file("tok", "/api/attendance/periods/2026-08/export")

    assert file.content == b"PK\x03\x04fake"
    assert file.content_type == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
    assert file.filename == "工资表.xlsx"

    # 没有 content-disposition 时退回路径最后一段
    respx.get(f"{BASE}/api/attendance/periods/2026-08/export").mock(
        return_value=httpx.Response(200, content=b"data", headers={"content-type": "application/octet-stream"}))
    assert (await api.fetch_file("tok", "/api/attendance/periods/2026-08/export")).filename == "export"


@respx.mock
async def test_bind_account_escapes_dotted_account_in_path_and_sends_employee_id(api):
    route = respx.post(f"{BASE}/api/attendance/wecom-accounts/li.si/bind").mock(
        return_value=httpx.Response(200, json={"created": 1, "updated": 0, "skippedClosed": 0, "skippedOther": 0, "batchIds": []})
    )
    slash = respx.post(f"{BASE}/api/attendance/wecom-accounts/a%2Fb/bind").mock(return_value=httpx.Response(200, json={}))

    await api.bind_account("tok", "li.si", "e1")
    await api.bind_account("tok", "a/b", "e2")

    assert json.loads(route.calls.last.request.content) == {"employeeId": "e1"}
    assert json.loads(slash.calls.last.request.content) == {"employeeId": "e2"}
    assert slash.calls.last.request.url.raw_path == b"/api/attendance/wecom-accounts/a%2Fb/bind"


async def test_create_bulk_import_posts_files_and_fixed_fields(mock_api):
    from hrc_mcp.backend import OutgoingFile
    route = mock_api.post("/api/attendance/bulk-imports").mock(return_value=httpx.Response(200, json={"id": "t1", "status": 0}))

    task = await HrcApi("http://host:8080").create_bulk_import("tok", [OutgoingFile("打卡.xlsx", b"PK1", "application/x"), OutgoingFile("请假.xlsx", b"PK2", "application/x")], "2026-09")

    assert task["id"] == "t1"
    req = route.calls.last.request
    body = req.content
    assert req.headers["authorization"] == "Bearer tok"
    assert body.count(b'name="Files"') == 2 and b"PK1" in body and b"PK2" in body
    assert b'name="Month"\r\n\r\n2026-09-01' in body
    assert b'name="StartImmediately"\r\n\r\nfalse' in body
    assert b'name="Source"\r\n\r\nMcp' in body
    assert b"RecalculatePeriods" not in body


@respx.mock
async def test_all_employees_pages_until_total_or_an_empty_page(api, monkeypatch):
    monkeypatch.setattr("hrc_mcp.backend._EMPLOYEE_PAGE", 2)
    pages = {"0": [{"id": "e1"}, {"id": "e2"}], "2": [{"id": "e3"}]}
    route = respx.get(f"{BASE}/api/attendance/employees").mock(
        side_effect=lambda request: httpx.Response(200, json={"totalCount": 3, "items": pages[request.url.params["SkipCount"]]})
    )

    items = await api.all_employees("tok")

    assert [i["id"] for i in items] == ["e1", "e2", "e3"]
    assert route.call_count == 2
    assert "Filter" not in route.calls.last.request.url.params
    assert "Status" not in route.calls.last.request.url.params

    # totalCount 偏大时遇到空页就停，不无限翻
    route.mock(side_effect=lambda request: httpx.Response(200, json={"totalCount": 99, "items": pages["0"] if request.url.params["SkipCount"] == "0" else []}))
    before = route.call_count
    assert len(await api.all_employees("tok")) == 2 and route.call_count - before == 2


@respx.mock
async def test_list_requests_builds_kind_path_and_merges_pages(api, monkeypatch):
    monkeypatch.setattr("hrc_mcp.backend._REQUEST_PAGE", 2)
    pages = {"0": [{"id": "r1"}, {"id": "r2"}], "2": [{"id": "r3"}]}
    route = respx.get(f"{BASE}/api/attendance/business-trip-requests").mock(
        side_effect=lambda request: httpx.Response(200, json={"totalCount": 3, "items": pages[request.url.params["SkipCount"]]})
    )

    items = await api.list_requests("tok", "business-trip", "e1", "2026-09-01", "2026-09-30")

    assert [i["id"] for i in items] == ["r1", "r2", "r3"]
    params = route.calls.last.request.url.params
    assert (params["EmployeeId"], params["From"], params["To"], params["MaxResultCount"]) == ("e1", "2026-09-01", "2026-09-30", "2")
    assert "Status" not in params


@respx.mock
async def test_day_facts_pages_by_employee_until_empty(api, monkeypatch):
    monkeypatch.setattr("hrc_mcp.backend._DAY_FACTS_PAGE", 2)
    # 翻页单位是员工：第一页 2 人共 4 行，第二页 1 人 2 行，之后空页
    pages = {
        "0": [{"employeeId": "e1", "date": "2026-09-01"}, {"employeeId": "e1", "date": "2026-09-02"},
              {"employeeId": "e2", "date": "2026-09-01"}, {"employeeId": "e2", "date": "2026-09-02"}],
        "2": [{"employeeId": "e3", "date": "2026-09-01"}, {"employeeId": "e3", "date": "2026-09-02"}],
        "4": [],
    }
    route = respx.get(f"{BASE}/api/attendance/periods/2026-09/day-facts").mock(
        side_effect=lambda request: httpx.Response(200, json={"totalCount": 3, "items": pages[request.url.params["SkipCount"]]})
    )

    rows = await api.day_facts("tok", "2026-09", department_id="d1", include_sub=False, group_id="g1", employee_ids=["e1", "e2"])

    assert len(rows) == 6
    assert [c.request.url.params["SkipCount"] for c in route.calls] == ["0", "2", "4"]
    params = route.calls.last.request.url.params
    assert params["MaxResultCount"] == "2"
    assert (params["DepartmentId"], params["IncludeSubDepartments"], params["AttendanceGroupId"]) == ("d1", "false", "g1")
    assert params.get_list("EmployeeIds") == ["e1", "e2"]


@respx.mock
async def test_list_assignments_on_pages_and_sends_group_filter(api, monkeypatch):
    monkeypatch.setattr("hrc_mcp.backend._ASSIGNMENT_PAGE", 2)
    pages = {"0": [{"id": "a1"}, {"id": "a2"}], "2": [{"id": "a3"}]}
    route = respx.get(f"{BASE}/api/attendance/assignments").mock(
        side_effect=lambda request: httpx.Response(200, json={"totalCount": 3, "items": pages[request.url.params["SkipCount"]]})
    )

    items = await api.list_assignments_on("tok", "2026-09-30", group_id="g1")

    assert [i["id"] for i in items] == ["a1", "a2", "a3"]
    assert route.call_count == 2
    params = route.calls.last.request.url.params
    assert (params["ActiveOn"], params["AttendanceGroupId"], params["MaxResultCount"]) == ("2026-09-30", "g1", "2")
    assert "EmployeeId" not in params
    assert all(c.request.url.params["Sorting"] == "CreationTime" for c in route.calls)


@respx.mock
async def test_all_punches_pages_one_employee_by_time(api, monkeypatch):
    monkeypatch.setattr("hrc_mcp.backend._PUNCH_PAGE", 2)
    pages = {"0": [{"id": "p1"}, {"id": "p2"}], "2": [{"id": "p3"}]}
    route = respx.get(f"{BASE}/api/attendance/punches").mock(
        side_effect=lambda request: httpx.Response(200, json={"totalCount": 3, "items": pages[request.url.params["SkipCount"]]})
    )

    items = await api.all_punches("tok", "e1", "2026-09-01", "2026-10-01")

    assert [i["id"] for i in items] == ["p1", "p2", "p3"]
    params = route.calls.last.request.url.params
    assert (params["EmployeeId"], params["From"], params["To"], params["Sorting"]) == ("e1", "2026-09-01", "2026-10-01", "punchTimeUtc")


async def test_403_is_a_business_rejection_only_with_an_attendance_code(mock_api):
    # ABP 把业务规则异常也映射成 403，带 Attendance: 错误码时是业务原因，不是权限
    from hrc_mcp.backend import OutgoingFile
    rules = {"overrides": ("Attendance:010203", "该日模式为休息，指定为工作日时必须指定班次。"),
             "upload": ("Attendance:010416", "一次最多上传 20 个文件、合计不超过 60 MB"),
             "start": ("Attendance:010414", "有阻止项，不能开始")}

    def body(rule):
        code, reason = rules[rule]
        return httpx.Response(403, json={"error": {"code": code, "message": reason}})
    mock_api.post("/api/attendance/schedule-overrides/batch/preview").mock(return_value=body("overrides"))
    mock_api.get("/api/attendance/periods/2026-09").mock(return_value=body("overrides"))
    mock_api.post("/api/attendance/bulk-imports").mock(return_value=body("upload"))
    mock_api.post("/api/attendance/bulk-imports/t1/start").mock(return_value=body("start"))
    api = HrcApi(BASE)
    calls = [("overrides", lambda: api.preview_schedule_overrides("tok", {})),
             ("overrides", lambda: api.get_period("tok", "2026-09")),
             ("upload", lambda: api.create_bulk_import("tok", [OutgoingFile("a.xlsx", b"x", "application/x")], "2026-09")),
             ("start", lambda: api.start_bulk_import("tok", "t1"))]
    for rule, call in calls:
        with pytest.raises(BackendError) as info:
            await call()
        assert not isinstance(info.value, Forbidden)
        assert (info.value.code, info.value.message) == rules[rule]

    abp_denied = {"error": {"code": "Volo.Authorization:010001", "message": "Authorization failed! Given policy has not granted."}}
    mock_api.post("/api/attendance/bulk-imports/t1/start").mock(side_effect=[httpx.Response(403, json=abp_denied), httpx.Response(403)])
    for _ in range(2):
        with pytest.raises(Forbidden) as err:
            await api.start_bulk_import("tok", "t1")
        assert err.value.message == "没有这个操作的权限"
