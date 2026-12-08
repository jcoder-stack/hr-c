import json

import httpx
import pytest

from hrc_mcp.backend import HrcApi
from hrc_mcp.changes import REGISTRY
from hrc_mcp.changes import bulk_makeup  # noqa: F401  导入即注册 bulk_makeup
from hrc_mcp.changes.resolve import ResolveError

from ..tools.fixtures import BASE, EMPLOYEE, mock_employee

PREVIEW = "/api/attendance/periods/2026-11/bulk-makeup/preview-entries"
REASON = "企微丢失卡"
KIND = REGISTRY["bulk_makeup"]


def api():
    return HrcApi(BASE)


def params(**entry):
    return {"period": "2026-11", "reason": REASON,
            "entries": [{"employee": "张三", "date": "2026-11-04", "punches": [{"side": "上班", "time": "08:51"}, {"side": "下班", "time": "次日 00:10", "segment": 2}], **entry}]}


async def test_preview_sends_entries_by_account_and_leaves_unset_fields_to_the_backend(mock_api):
    mock_employee(mock_api)
    route = mock_api.post(PREVIEW).mock(return_value=httpx.Response(200, json={"cards": 2, "people": 1, "days": 1, "skipped": [], "errors": []}))

    result = await KIND.preview(api(), "tok", params(), [])

    assert result.block_reason == ""
    assert json.loads(route.calls.last.request.content) == {"entries": [{
        "weComAccount": "zhangsan", "date": "2026-11-04", "remark": REASON,
        # 没说第几段就不传，由后端按这一侧唯一缺的那张卡落段；没说计不计补卡次数也不传
        "cards": [{"side": 0, "time": "08:51"}, {"side": 1, "time": "次日 00:10", "segment": 2}]}]}
    assert result.payload == {"period": "2026-11", "body": json.loads(route.calls.last.request.content)}
    assert (result.structured["cards"], result.structured["autoRecalculates"]) == (2, True)


@pytest.mark.parametrize("response, refused", [
    ({"cards": 1, "people": 1, "days": 1, "skipped": [], "errors": [{"row": 1, "column": "第1段上班", "kind": 5, "message": "「8点」认不出"}]}, True),
    ({"cards": 0, "people": 0, "days": 0, "skipped": [{"row": 1, "column": "第1段上班", "reason": 1}], "errors": []}, True),
    ({"cards": 1, "people": 1, "days": 1, "skipped": [{"row": 1, "column": "第1段上班", "reason": 1}], "errors": []}, False),
])
async def test_any_error_or_nothing_to_add_refuses_the_whole_batch(mock_api, response, refused):
    mock_employee(mock_api)
    mock_api.post(PREVIEW).mock(return_value=httpx.Response(200, json=response))

    result = await KIND.preview(api(), "tok", params(), [])

    assert (result.block_reason == "refused") is refused


async def test_count_as_makeup_entry_overrides_the_shared_value(mock_api):
    mock_employee(mock_api)
    route = mock_api.post(PREVIEW).mock(return_value=httpx.Response(200, json={"cards": 1, "people": 1, "days": 1, "skipped": [], "errors": []}))

    await KIND.preview(api(), "tok", {**params(count_as_makeup=False), "count_as_makeup": True}, [])

    assert json.loads(route.calls.last.request.content)["entries"][0]["countAsMakeup"] is False


@pytest.mark.parametrize("change, employee", [
    ({"punches": [{"side": "上午", "time": "08:51"}]}, EMPLOYEE),
    ({"punches": []}, EMPLOYEE),
    ({}, {**EMPLOYEE, "externalIds": []}),
])
async def test_bad_entries_or_people_without_wecom_account_are_refused_before_the_backend(mock_api, change, employee):
    mock_api.get("/api/attendance/employees").mock(return_value=httpx.Response(200, json={"items": [employee], "totalCount": 1}))
    route = mock_api.post(PREVIEW)

    with pytest.raises(ResolveError):
        await KIND.preview(api(), "tok", params(**change), [])
    assert not route.called


async def test_execute_imports_the_previewed_entries(mock_api):
    route = mock_api.post("/api/attendance/periods/2026-11/bulk-makeup/import-entries").mock(return_value=httpx.Response(200, json={"cards": 2, "people": 1, "days": 1}))
    body = {"entries": [{"weComAccount": "zhangsan", "date": "2026-11-04", "cards": [{"side": 0, "time": "08:51"}], "remark": REASON}]}

    await KIND.execute(api(), "tok", {"period": "2026-11", "body": body})

    assert json.loads(route.calls.last.request.content) == body
