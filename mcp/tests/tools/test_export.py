import httpx

from hrc_mcp.backend import HrcApi
from hrc_mcp.download_store import DownloadStore
from hrc_mcp.tools import export
from hrc_mcp.tools.period_issues import TYPE_BY_LABEL

from .fixtures import BASE, mock_employee

WORKBENCH_STALE = {"status": 0, "configChangedSinceLastRun": True, "configChangedAtUtc": "2026-09-05T03:00:00Z",
                   "importedSinceLastRun": False, "lastRunId": None, "uncalculatedDays": 0,
                   "summarizedAtUtc": "2026-09-01T01:00:00Z", "summarizedEmployees": 310,
                   "issueDays": 40, "issueEmployees": 25, "setupIssues": {"NoAssignment": 3, "RuleConflict": 2}}
WORKBENCH_FRESH = {**WORKBENCH_STALE, "configChangedSinceLastRun": False}
WORKBENCH_CLOSED = {**WORKBENCH_STALE, "status": 1}


DEPTS = {"items": [{"id": "d1", "name": "生产部", "parentId": None}, {"id": "d2", "name": "一线", "parentId": "d1"}]}


def _entry(out):
    return export.STORE.take(out.structured["downloadUrl"].rsplit("/", 1)[-1])


def _setup(settings, mock_api):
    export.STORE = DownloadStore()
    export.RESOURCE_URL = settings.resource_url
    return export.STORE


async def test_monthly_export_warns_stale_before_a_one_shot_link_and_marks_closed_periods(settings, mock_api):
    store = _setup(settings, mock_api)
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=WORKBENCH_STALE))
    mock_api.get("/api/attendance/periods/2026-07").mock(return_value=httpx.Response(200, json=WORKBENCH_CLOSED))

    out = await export.run(HrcApi(BASE), "tok", {"period": "2026-08"})

    link = out.structured["downloadUrl"]
    assert link.startswith(settings.resource_url.rstrip("/") + "/download/") and link in out.text
    assert out.text.index("数字可能已过时") < out.text.index(link)
    entry = store.take(link.rsplit("/", 1)[-1])
    assert entry.path == "/api/attendance/periods/2026-08/export" and ("Format", "xlsx") in entry.params and entry.access_token == "tok"
    assert out.structured["stale"] is True and out.structured["closed"] is False
    assert out.structured["expiresInSeconds"] == 600 and out.structured["oneShot"] is True
    closed = await export.run(HrcApi(BASE), "tok", {"period": "2026-07"})
    assert closed.structured["closed"] is True and closed.structured["stale"] is False


async def test_monthly_export_by_department_as_csv_resolves_department_to_id(settings, mock_api):
    _setup(settings, mock_api)
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=WORKBENCH_FRESH))
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": [{"id": "d1", "name": "生产部", "parentId": None}]}))

    out = await export.run(HrcApi(BASE), "tok", {"period": "2026-08", "department": "生产部", "format": "csv"})

    entry = _entry(out)
    assert ("DepartmentIds", "d1") in entry.params and ("Format", "csv") in entry.params
    assert out.structured["filters"]["department"] == "生产部"


async def test_bad_input_is_refused_without_a_link(settings, mock_api):
    _setup(settings, mock_api)
    cases = [({"period": "2026-08", "kind": "配置问题", "department": "生产部"}, "bad_input"),
             ({"period": "2026-08", "kind": "异常", "types": ["摸鱼"]}, "bad_type"),
             ({"kind": "排班异常"}, "bad_input"),
             # 排班异常只能导整期全公司：带了筛选不能悄悄导出全公司
             ({"kind": "排班异常", "period": "2026-09", "department": "生产部"}, "bad_input"),
             ({"kind": "打卡名单", "period": "2026-09", "employee": "张三"}, "bad_input")]
    for args, outcome in cases:
        out = await export.run(HrcApi(BASE), "tok", args)
        assert out.is_error is True and out.structured["outcome"] == outcome, args
    assert export.STORE._entries == {}


async def test_setup_issues_export_scope_sums_setup_issue_counts(settings, mock_api):
    _setup(settings, mock_api)
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=WORKBENCH_FRESH))

    out = await export.run(HrcApi(BASE), "tok", {"period": "2026-08", "kind": "配置问题"})

    assert "配置问题 5 个" in out.text
    assert out.structured["scope"]["setupIssuesTotal"] == 5


async def test_monthly_export_by_employee_resolves_to_id(settings, mock_api):
    _setup(settings, mock_api)
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=WORKBENCH_FRESH))
    mock_employee(mock_api)

    out = await export.run(HrcApi(BASE), "tok", {"period": "2026-08", "employee": "张三"})

    assert ("EmployeeId", "e1") in _entry(out).params
    assert out.structured["filters"]["employee"] == "张三（zhangsan）" and out.structured["scope"]["filtered"] is True


async def test_issue_export_carries_data_completeness_hints(settings, mock_api):
    _setup(settings, mock_api)
    coverage = [{"kind": "Punch", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-31", "lastBatchId": "b1", "skippedNotInRoster": 0},
                {"kind": "Leave", "coveredFrom": "2026-08-01", "coveredThrough": "2026-08-31", "lastBatchId": "b2", "skippedNotInRoster": 0}]
    workbench = {**WORKBENCH_FRESH, "dateFrom": "2026-08-01", "dateTo": "2026-08-31", "importCoverage": coverage}
    route = mock_api.get("/api/attendance/periods/2026-08")

    route.mock(return_value=httpx.Response(200, json={**workbench, "importCoverage": [coverage[0], {**coverage[1], "skippedNotInRoster": 3}]}))
    hinted = await export.run(HrcApi(BASE), "tok", {"period": "2026-08", "kind": "异常"})
    route.mock(return_value=httpx.Response(200, json=workbench))
    clean = await export.run(HrcApi(BASE), "tok", {"period": "2026-08", "kind": "异常"})

    hints = {c["kind"]: c["hints"] for c in hinted.structured["dataCompleteness"]["importCoverage"]}
    assert hints["打卡"] == [] and len(hints["请假"]) == 1 and "3 行" in hints["请假"][0]
    assert all(c["hints"] == [] for c in clean.structured["dataCompleteness"]["importCoverage"])


async def test_issue_export_passes_the_lists_filters_to_the_backend(settings, mock_api):
    _setup(settings, mock_api)
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=WORKBENCH_FRESH))
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json=DEPTS))

    out = await export.run(HrcApi(BASE), "tok", {"period": "2026-08", "kind": "异常", "department": "生产部",
                                                  "types": ["迟到", "旷工"], "reviewed": False, "status": "可补"})

    assert out.is_error is False and out.structured["outcome"] == "ok"
    entry = _entry(out)
    assert entry.kind == "issues" and entry.path == "/api/attendance/periods/2026-08/issues/export"
    assert ("DepartmentId", "d1") in entry.params and ("IncludeSubDepartments", "true") in entry.params
    assert ("Reviewed", "false") in entry.params and ("Status", "Open") in entry.params
    assert [v for k, v in entry.params if k == "IssueTypes"] == [TYPE_BY_LABEL["迟到"], TYPE_BY_LABEL["旷工"]]
    assert out.structured["filters"]["department"] == "生产部" and out.structured["filters"]["types"] == ["迟到", "旷工"]
    assert out.structured["scope"] == {"filtered": True}


async def test_issue_export_without_filters_ignores_format_and_says_so(settings, mock_api):
    _setup(settings, mock_api)
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=WORKBENCH_FRESH))

    out = await export.run(HrcApi(BASE), "tok", {"period": "2026-08", "kind": "异常", "format": "csv"})

    assert out.is_error is False and {k for k, _ in _entry(out).params} <= {"IncludeSubDepartments"}
    assert "Excel" in out.text.split("② 结论")[1].split("③")[0]


async def test_issue_export_ambiguous_department_reports_ambiguity_and_gives_no_link(settings, mock_api):
    _setup(settings, mock_api)
    mock_api.get("/api/attendance/periods/2026-08").mock(return_value=httpx.Response(200, json=WORKBENCH_FRESH))
    mock_api.get("/api/attendance/departments").mock(return_value=httpx.Response(200, json={"items": [
        {"id": "d1", "name": "生产部", "parentId": None}, {"id": "d3", "name": "一线", "parentId": "d1"},
        {"id": "d4", "name": "质检部", "parentId": None}, {"id": "d5", "name": "一线", "parentId": "d4"}]}))

    out = await export.run(HrcApi(BASE), "tok", {"period": "2026-08", "kind": "异常", "department": "一线"})

    assert out.is_error is True and out.structured["outcome"] == "unresolved"
    assert "2 个同名部门" in out.text and "/download/" not in out.text and export.STORE._entries == {}


async def test_schedule_anomalies_export_is_by_period_and_says_how_many_people(settings, mock_api):
    # 排班异常名单：本周期到今天；人数只算待处理，已核对不改的人天文件里也列，人数要另说
    _setup(settings, mock_api)
    mock_api.get("/api/attendance/periods/2026-09/schedule-anomalies/summary").mock(return_value=httpx.Response(200, json={
        "people": 3, "offSchedulePeople": 2, "offScheduleReviewedPeople": 5, "shiftMismatchPeople": 1, "groups": []}))

    out = await export.run(HrcApi(BASE), "tok", {"kind": "排班异常", "period": "2026-09"})

    entry = _entry(out)
    assert entry.path == "/api/attendance/periods/2026-09/schedule-anomalies/export" and entry.params == []
    assert out.structured["scope"] == {"people": 3, "offSchedulePeople": 2, "offScheduleReviewedPeople": 5, "shiftMismatchPeople": 1}
    assert "待处理 2 人" in out.text and "已核对不改 5 人" in out.text

