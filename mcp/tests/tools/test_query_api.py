import json

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.tools import query_api

from .fixtures import BASE


async def test_paged_response_has_total_count_json_body_and_next_step_hint(mock_api):
    body = {"items": [{"id": "e1"}, {"id": "e2"}], "totalCount": 42}
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json=body))

    out = await query_api.run(HrcApi(BASE), "tok", {"path": "/api/attendance/employees"})

    assert out.is_error is False and json.dumps(body, ensure_ascii=False, indent=1) in out.text
    assert out.structured == {**out.structured, "status": 200, "shape": "paged", "totalCount": 42, "truncated": False, "body": body}


async def test_export_path_is_rejected_and_points_at_hrc_export(mock_api):
    out = await query_api.run(HrcApi(BASE), "tok", {"path": "/api/attendance/periods/2026-08/export"})

    assert out.is_error is True
    assert "hrc_export" in out.text


@pytest.mark.parametrize("path", ["/api/abp/application-configuration", "/api/attendance/../secret"],
                         ids=["non-attendance-prefix", "path-traversal"])
async def test_paths_outside_attendance_are_rejected(mock_api, path):
    out = await query_api.run(HrcApi(BASE), "tok", {"path": path})

    assert out.is_error is True
    assert not mock_api.calls


async def test_forbidden_status_reports_no_permission_for_this_endpoint(mock_api):
    mock_api.get("/api/attendance/employees").mock(
        return_value=httpx.Response(403, json={"error": {"code": "Attendance:010301", "message": "禁止"}}))

    out = await query_api.run(HrcApi(BASE), "tok", {"path": "/api/attendance/employees"})

    assert out.is_error is True and "没有这个接口的权限" in out.text
    assert "Attendance:" not in out.text and "010301" not in out.text


async def test_large_response_is_truncated_in_text_but_not_in_structured_body(mock_api):
    body = {"items": [{"id": f"e{i}", "name": "x" * 100} for i in range(1000)], "totalCount": 1000}
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json=body))

    out = await query_api.run(HrcApi(BASE), "tok", {"path": "/api/attendance/employees"})

    assert "已截断" in out.text
    assert out.structured["truncated"] is True
    assert out.structured["body"] == body


async def test_query_array_values_repeat_as_multiple_params(mock_api):
    route = mock_api.get("/api/attendance/issues").mock(return_value=httpx.Response(200, json={"items": [], "totalCount": 0}))

    out = await query_api.run(HrcApi(BASE), "tok", {"path": "/api/attendance/issues", "query": {"IssueTypes": ["Absence", "Late"]}})

    assert route.calls.last.request.url.params.get_list("IssueTypes") == ["Absence", "Late"]
    assert out.is_error is False
