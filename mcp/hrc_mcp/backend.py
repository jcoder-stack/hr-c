import urllib.parse
from dataclasses import dataclass
from typing import Any

import httpx


@dataclass
class FileContent:
    content: bytes
    content_type: str
    filename: str


@dataclass
class OutgoingFile:
    name: str
    content: bytes
    content_type: str


# 与 ABP 列表接口的默认上限一致；翻页取全时每页取满，减少往返
_EMPLOYEE_PAGE = 1000
_REQUEST_PAGE = 1000
_ASSIGNMENT_PAGE = 1000
_ADJUSTED_PAGE = 1000
_PUNCH_PAGE = 1000
# 技术常量：day-facts 按人翻页，每页含这些人整个周期的日行，页大小按人数而不是行数
_DAY_FACTS_PAGE = 50
_SUMMARY_PAGE = 1000


def _version_query(effective_from: str | None) -> str:
    return f"effectiveFrom={effective_from}" if effective_from else "undatedVersion=true"


class BackendError(Exception):
    """后端拒绝或失败。code 是 ABP 错误码(可空)，message 是后端给的人话；工具层负责翻译，不把 code 丢给模型。"""

    def __init__(self, status: int, code: str | None, message: str):
        super().__init__(message)
        self.status, self.code, self.message = status, code, message


class Unauthorized(BackendError):
    pass


class Forbidden(BackendError):
    pass


def _account(account: str) -> str:
    # 企微账号可能含点号或斜杠，进路径前整体转义
    return urllib.parse.quote(account, safe="")


class HrcApi:
    def __init__(self, base_url: str, timeout: float = 30.0, transport: httpx.AsyncBaseTransport | None = None, verify: bool = True):
        # verify=False 只给本地开发的自签名证书用；生产走容器内网明文 http，用不到
        self._client = httpx.AsyncClient(base_url=base_url, timeout=timeout, transport=transport, verify=verify)

    async def aclose(self) -> None:
        await self._client.aclose()

    async def _get(self, token: str, path: str, params: list[tuple[str, Any]] | dict[str, Any] | None = None) -> Any:
        # 后端会给 API 响应种 antiforgery cookie；带着它再发写请求会被当成浏览器会话校验 RequestVerificationToken 而被拒。MCP 只用 Bearer，不要 cookie
        self._client.cookies.clear()
        response = await self._client.get(path, params=params, headers={"Authorization": f"Bearer {token}"})
        _check(response)
        if response.status_code == 204 or not response.content:
            return None
        body = response.json()
        return None if body is None else body

    async def list_employees(self, token: str, *, filter: str, status: int | None = None, max_results: int = 50) -> list[dict]:
        params: dict[str, Any] = {"Filter": filter, "MaxResultCount": max_results, "SkipCount": 0}
        if status is not None:
            params["Status"] = status
        return (await self._get(token, "/api/attendance/employees", params))["items"]

    async def all_employees(self, token: str) -> list[dict]:
        """分页取全部员工（含离职）。totalCount 可能在翻页间变化，所以空页也终止。"""
        items: list[dict] = []
        while True:
            body = await self._get(token, "/api/attendance/employees", {"MaxResultCount": _EMPLOYEE_PAGE, "SkipCount": len(items)})
            page = body["items"]
            items.extend(page)
            if not page or len(items) >= body["totalCount"]:
                return items

    async def tags_by_employees(self, token: str, employee_ids: list[str]) -> dict[str, list[dict]]:
        if not employee_ids:
            return {}
        body = await self._get(token, "/api/attendance/employee-tags/by-employees", [("EmployeeIds", i) for i in employee_ids])
        return {row["employeeId"]: row["tags"] for row in body["items"]}

    async def resolve_schedule(self, token: str, employee_id: str, date: str) -> dict | None:
        return await self._get(token, "/api/attendance/schedules/resolve", {"employeeId": employee_id, "date": date})

    async def list_employee_schedule_overrides(self, token: str, employee_id: str, date: str) -> list[dict]:
        """这个人这天的员工排班覆盖（Scope=0 即员工）；带 correctionId 的是纠正顺手排上的班。"""
        body = await self._get(token, "/api/attendance/schedule-overrides",
                               {"Scope": 0, "TargetId": employee_id, "From": date, "To": date, "MaxResultCount": 10})
        return body["items"] if isinstance(body, dict) else body or []

    async def list_schedules(self, token: str, employee_id: str, from_: str, to: str) -> list[dict]:
        """区间内已生成的排班行；没生成的日子没有行。"""
        body = await self._get(token, "/api/attendance/schedules", {"EmployeeId": employee_id, "From": from_, "To": to})
        return body["items"] if isinstance(body, dict) else body or []

    async def list_requests(self, token: str, kind: str, employee_id: str | None, from_: str, to: str, *, status: int | None = None) -> list[dict]:
        """区间内某类单据（leave / outing / business-trip / makeup）全量，employee_id 为空时是所有人，status 为空时不按状态筛；totalCount 可能在翻页间变化，所以空页也终止。"""
        items: list[dict] = []
        while True:
            params = {"From": from_, "To": to, "MaxResultCount": _REQUEST_PAGE, "SkipCount": len(items)}
            if employee_id:
                params["EmployeeId"] = employee_id
            if status is not None:
                params["Status"] = status
            body = await self._get(token, f"/api/attendance/{kind}-requests", params)
            page = body["items"]
            items.extend(page)
            if not page or len(items) >= body["totalCount"]:
                return items

    async def schedule_anomaly_summary(self, token: str, code: str) -> dict:
        return await self._get(token, f"/api/attendance/periods/{code}/schedule-anomalies/summary")

    async def unscheduled_punches(self, token: str, dates: list[str], department_id: str | None = None) -> list[dict]:
        """这几天没排上班却打了卡的人，每人每天一行，带当天全部打卡时刻。"""
        params: list[tuple[str, Any]] = [("Dates", d) for d in dates]
        if department_id:
            params.append(("DepartmentId", department_id))
        return (await self._get(token, "/api/attendance/punches/unscheduled", params))["items"]

    async def day_facts(
        self, token: str, code: str, *, department_id: str | None = None, include_sub: bool = True,
        group_id: str | None = None, employee_ids: list[str] | None = None,
    ) -> list[dict]:
        """周期内的人日核算事实全量。后端按员工翻页（items 是这页员工的全部日行），所以 SkipCount 按人数推进，空页终止。"""
        rows: list[dict] = []
        skip = 0
        while True:
            params: list[tuple[str, Any]] = [("IncludeSubDepartments", _form_value(include_sub)), ("SkipCount", skip), ("MaxResultCount", _DAY_FACTS_PAGE)]
            if department_id:
                params.append(("DepartmentId", department_id))
            if group_id:
                params.append(("AttendanceGroupId", group_id))
            params.extend(("EmployeeIds", i) for i in employee_ids or [])
            page = (await self._get(token, f"/api/attendance/periods/{code}/day-facts", params))["items"]
            if not page:
                return rows
            rows.extend(page)
            skip += _DAY_FACTS_PAGE

    async def group_schedules(self, token: str, group_id: str, from_: str, to: str) -> list[dict]:
        """考勤组名下所有人在区间内已生成的排班行。"""
        body = await self._get(token, f"/api/attendance/schedules/groups/{group_id}", {"From": from_, "To": to})
        return body["items"]

    async def roster(self, token: str, employee_ids: list[str], from_: str, to: str) -> dict:
        """一批人在区间内的排班总览：{employees, days, overrides}。"""
        params = [("EmployeeIds", i) for i in employee_ids] + [("From", from_), ("To", to)]
        return await self._get(token, "/api/attendance/schedules/roster", params)

    async def get_group(self, token: str, group_id: str) -> dict:
        return await self._get(token, f"/api/attendance/attendance-groups/{group_id}")

    async def get_shift(self, token: str, shift_id: str) -> dict:
        return await self._get(token, f"/api/attendance/shifts/{shift_id}")

    async def get_group_version(self, token: str, group_id: str, on: str) -> dict:
        """那天在用的一版规则（审计字段与版本列表取组本身）。"""
        return await self._get(token, f"/api/attendance/attendance-groups/{group_id}/version", {"date": on})

    async def get_shift_version(self, token: str, shift_id: str, on: str) -> dict:
        return await self._get(token, f"/api/attendance/shifts/{shift_id}/version", {"date": on})

    async def application_configuration(self, token: str) -> dict:
        return await self._get(token, "/api/abp/application-configuration")

    async def list_periods(self, token: str) -> list[dict]:
        return (await self._get(token, "/api/attendance/periods"))["items"]

    async def period_for_date(self, token: str, d: str) -> dict | None:
        """包含这一天的周期；周期起止由租户配置决定，不能按自然月推。"""
        items = (await self._get(token, "/api/attendance/periods", {"from": d, "to": d}))["items"]
        return items[0] if items else None

    async def get_period(self, token: str, code: str) -> dict:
        return await self._get(token, f"/api/attendance/periods/{code}")

    async def get_close_readiness(self, token: str, code: str) -> dict:
        return await self._get(token, f"/api/attendance/periods/{code}/close-readiness")

    async def list_setup_issues(self, token: str, code: str, *, issue_type: str | None = None, department_id: str | None = None, employee_id: str | None = None) -> dict:
        params: dict[str, Any] = {"IncludeSubDepartments": "true"}
        if issue_type:
            params["Type"] = issue_type
        if department_id:
            params["DepartmentId"] = department_id
        if employee_id:
            params["EmployeeId"] = employee_id
        return await self._get(token, f"/api/attendance/periods/{code}/setup-issues", params)

    async def list_departments(self, token: str, filter: str) -> list[dict]:
        return (await self._get(token, "/api/attendance/departments", {"Filter": filter}))["items"]

    async def list_shifts(self, token: str) -> list[dict]:
        return (await self._get(token, "/api/attendance/shifts", {"MaxResultCount": 200}))["items"]

    async def list_calendars(self, token: str, *, code: str | None = None, year: int | None = None) -> list[dict]:
        # 不带页大小后端只回第一页（10 本），日历按年建，很容易超过
        params: dict[str, Any] = {"MaxResultCount": 200}
        if code is not None:
            params["Code"] = code
        if year is not None:
            params["Year"] = year
        return (await self._get(token, "/api/attendance/holiday-calendars", params))["items"]

    async def list_groups(self, token: str) -> list[dict]:
        return (await self._get(token, "/api/attendance/attendance-groups", {"MaxResultCount": 200}))["items"]

    async def list_tags(self, token: str) -> list[dict]:
        return (await self._get(token, "/api/attendance/employee-tags", {"MaxResultCount": 500}))["items"]

    async def list_rules(self, token: str) -> list[dict]:
        return (await self._get(token, "/api/attendance/assignment-rules", {"MaxResultCount": 500}))["items"]

    async def get_rule(self, token: str, rule_id: str) -> dict:
        return await self._get(token, f"/api/attendance/assignment-rules/{rule_id}")

    async def list_assignments(self, token: str, employee_id: str, active_on: str) -> list[dict]:
        return (await self._get(token, "/api/attendance/assignments", {"EmployeeId": employee_id, "ActiveOn": active_on, "MaxResultCount": 50}))["items"]

    async def list_assignments_on(self, token: str, active_on: str, *, group_id: str | None = None, department_id: str | None = None) -> list[dict]:
        """某天生效的分配全量（可限定考勤组；部门按员工现在所在的部门筛，含下级）。"""
        params: dict[str, Any] = {"ActiveOn": active_on}
        if group_id:
            params["AttendanceGroupId"] = group_id
        if department_id:
            params["DepartmentId"] = department_id
        return await self._all_assignments(token, params)

    async def list_employee_assignments(self, token: str, employee_id: str) -> list[dict]:
        """某人的全部分配（各日期段，含已过期的），由调用方按区间筛。"""
        return await self._all_assignments(token, {"EmployeeId": employee_id})

    async def _all_assignments(self, token: str, filters: dict[str, Any]) -> list[dict]:
        """totalCount 可能在翻页间变化，所以空页也终止。"""
        items: list[dict] = []
        while True:
            # 按偏移翻页要求顺序固定；后端默认按生效日排，同一天生效的大批记录之间顺序不定，翻页会漏条或重条。
            # 后端只认一个排序字段，CreationTime 最接近唯一
            params = {**filters, "MaxResultCount": _ASSIGNMENT_PAGE, "SkipCount": len(items), "Sorting": "CreationTime"}
            body = await self._get(token, "/api/attendance/assignments", params)
            page = body["items"]
            items.extend(page)
            if not page or len(items) >= body["totalCount"]:
                return items

    async def get_settings(self, token: str) -> dict:
        return await self._get(token, "/api/attendance/settings")

    async def list_request_policies(self, token: str) -> list[dict]:
        # 后端按 ListResultDto 一次返回全部，没有分页参数
        return (await self._get(token, "/api/attendance/request-policies"))["items"]

    async def leave_type_map(self, token: str) -> dict:
        return await self._get(token, "/api/attendance/import-mappings/leave-types")

    async def list_scenarios(self, token: str, scenario: str) -> list[dict]:
        return (await self._get(token, "/api/attendance/assignments/scenarios", {"Scenario": scenario}))["items"]

    async def list_all_departments(self, token: str) -> list[dict]:
        return (await self._get(token, "/api/attendance/departments"))["items"]

    async def get_employee_period(self, token: str, code: str, employee_id: str) -> dict:
        return await self._get(token, f"/api/attendance/periods/{code}/employees/{employee_id}")

    async def list_period_summaries(self, token: str, code: str) -> list[dict]:
        """周期汇总全量（每人一行）；totalCount 可能在翻页间变化，所以空页也终止。"""
        items: list[dict] = []
        while True:
            body = await self._get(token, f"/api/attendance/periods/{code}/summaries", {"MaxResultCount": _SUMMARY_PAGE, "SkipCount": len(items)})
            page = body["items"]
            items.extend(page)
            if not page or len(items) >= body["totalCount"]:
                return items

    async def list_adjusted_requests(self, token: str, code: str, *, department_id: str | None = None, category: int | None = None,
                                     skip: int = 0, max_results: int = _ADJUSTED_PAGE) -> dict:
        params: list[tuple[str, Any]] = [("IncludeSubDepartments", "true"), ("SkipCount", skip), ("MaxResultCount", max_results)]
        if category is not None:
            params.append(("Category", category))
        if department_id:
            params.append(("DepartmentId", department_id))
        return await self._get(token, f"/api/attendance/periods/{code}/adjusted-requests", params)

    async def fetch_file(self, token: str, path: str, params: list[tuple[str, Any]] | dict[str, Any] | None = None) -> FileContent:
        # 下载路由现拉现传，不落盘；cookie 清理原因同 _get
        self._client.cookies.clear()
        response = await self._client.get(path, params=params, headers={"Authorization": f"Bearer {token}"})
        _check(response)
        return FileContent(response.content, response.headers.get("content-type", "application/octet-stream"), _filename(response, path))

    async def get_json(self, token: str, path: str, params: list[tuple[str, Any]] | dict[str, Any] | None = None) -> tuple[int, Any]:
        # 状态码由调用方（hrc_query_api）自己讲给模型听，这里只管拿数据，不抛业务状态码
        self._client.cookies.clear()
        response = await self._client.get(path, params=params, headers={"Authorization": f"Bearer {token}"})
        try:
            body = response.json()
        except ValueError:
            body = response.text
        return response.status_code, body

    async def list_issue_summaries(self, token: str, *, from_: str, to: str, department_id: str | None = None, group_id: str | None = None,
                                   issue_types: list[str] | None = None, reviewed: bool | None = None, max_results: int = 200, skip: int = 0) -> dict:
        params: list[tuple[str, Any]] = [("From", from_), ("To", to), ("IncludeSubDepartments", "true"), ("MaxResultCount", max_results), ("SkipCount", skip)]
        if department_id: params.append(("DepartmentId", department_id))
        if group_id: params.append(("AttendanceGroupId", group_id))
        if reviewed is not None: params.append(("Reviewed", "true" if reviewed else "false"))
        params += [("IssueTypes", t) for t in issue_types or []]
        return await self._get(token, "/api/attendance/issues/by-employee", params)

    async def list_issues(self, token: str, *, from_: str, to: str, employee_id: str | None = None, department_id: str | None = None, group_id: str | None = None,
                          issue_types: list[str] | None = None, reviewed: bool | None = None, status: str | None = None, max_results: int = 200, skip: int = 0) -> dict:
        params: list[tuple[str, Any]] = [("From", from_), ("To", to), ("IncludeSubDepartments", "true"), ("MaxResultCount", max_results), ("SkipCount", skip)]
        if employee_id: params.append(("EmployeeId", employee_id))
        if department_id: params.append(("DepartmentId", department_id))
        if group_id: params.append(("AttendanceGroupId", group_id))
        if reviewed is not None: params.append(("Reviewed", "true" if reviewed else "false"))
        if status: params.append(("Status", status))
        params += [("IssueTypes", t) for t in issue_types or []]
        return await self._get(token, "/api/attendance/issues", params)

    async def _send(self, method: str, token: str, path: str, json: Any = None) -> Any:
        # 后端会给 API 响应种 antiforgery cookie；带着它再发写请求会被当成浏览器会话校验 RequestVerificationToken 而被拒。MCP 只用 Bearer，不要 cookie
        self._client.cookies.clear()
        response = await self._client.request(method, path, json=json, headers={"Authorization": f"Bearer {token}"})
        _check(response)
        return response.json() if response.content else None

    async def list_unbound_accounts(self, token: str, *, status: int | None = None, filter: str | None = None, max_results: int = 50) -> dict:
        params: dict[str, Any] = {"MaxResultCount": max_results, "SkipCount": 0}
        if status is not None:
            params["Status"] = status
        if filter:
            params["Filter"] = filter
        return await self._get(token, "/api/attendance/wecom-accounts", params)

    async def preview_bind_account(self, token, account, employee_id):
        return await self._get(token, f"/api/attendance/wecom-accounts/{_account(account)}/bind-preview", {"employeeId": employee_id})

    async def bind_account(self, token, account, employee_id):
        return await self._send("POST", token, f"/api/attendance/wecom-accounts/{_account(account)}/bind", {"employeeId": employee_id})

    async def ignore_account(self, token, account):
        return await self._send("POST", token, f"/api/attendance/wecom-accounts/{_account(account)}/ignore")

    async def unbind_account(self, token, employee_id):
        return await self._send("POST", token, f"/api/attendance/wecom-accounts/by-employee/{employee_id}/unbind")

    async def list_import_batches(self, token: str, max_results: int) -> list[dict]:
        return (await self._get(token, "/api/attendance/imports", {"MaxResultCount": max_results}))["items"]

    async def rule_members(self, token, rule_id): return await self._get(token, f"/api/attendance/assignment-rules/{rule_id}/members")
    async def preview_rule(self, token, body): return await self._send("POST", token, "/api/attendance/assignment-rules/preview", body)
    async def create_rule(self, token, body): return await self._send("POST", token, "/api/attendance/assignment-rules", body)
    async def update_rule(self, token, rule_id, body): return await self._send("PUT", token, f"/api/attendance/assignment-rules/{rule_id}", body)
    async def preview_prioritise(self, token, rule_id, below): return await self._send("POST", token, f"/api/attendance/assignment-rules/{rule_id}/prioritise/preview", {"belowRuleId": below})
    async def prioritise(self, token, rule_id, below): return await self._send("POST", token, f"/api/attendance/assignment-rules/{rule_id}/prioritise", {"belowRuleId": below})
    async def create_tag(self, token, body): return await self._send("POST", token, "/api/attendance/employee-tags", body)
    async def preview_tag_update(self, token, tag_id, body): return await self._send("POST", token, f"/api/attendance/employee-tags/{tag_id}/update/preview", body)
    async def update_tag(self, token, tag_id, body): return await self._send("PUT", token, f"/api/attendance/employee-tags/{tag_id}", body)
    async def preview_tag_add_employees(self, token, tag_id, ids): return await self._send("POST", token, f"/api/attendance/employee-tags/{tag_id}/members/employees/preview", {"employeeIds": ids})
    async def tag_add_employees(self, token, tag_id, ids): return await self._send("POST", token, f"/api/attendance/employee-tags/{tag_id}/members/employees", {"employeeIds": ids})
    async def preview_tag_add_department(self, token, tag_id, dept_id, include_sub): return await self._send("POST", token, f"/api/attendance/employee-tags/{tag_id}/members/departments/preview", {"departmentId": dept_id, "includeSubDepartments": include_sub})
    async def tag_add_department(self, token, tag_id, dept_id, include_sub): return await self._send("POST", token, f"/api/attendance/employee-tags/{tag_id}/members/departments", {"departmentId": dept_id, "includeSubDepartments": include_sub})
    async def get_tag_members(self, token, tag_id): return await self._get(token, f"/api/attendance/employee-tags/{tag_id}/members")
    async def preview_tag_remove_members(self, token, tag_id, member_ids): return await self._send("POST", token, f"/api/attendance/employee-tags/{tag_id}/members/remove/preview", {"memberIds": member_ids})
    async def tag_remove_members(self, token, tag_id, member_ids): return await self._send("POST", token, f"/api/attendance/employee-tags/{tag_id}/members/remove", {"memberIds": member_ids})
    async def preview_batch(self, token, body): return await self._send("POST", token, "/api/attendance/assignments/batch/preview", body)
    async def create_batch(self, token, body): return await self._send("POST", token, "/api/attendance/assignments/batch", body)
    async def preview_group_update(self, token, group_id, body): return await self._send("POST", token, f"/api/attendance/attendance-groups/{group_id}/update/preview", body)
    async def update_group(self, token, group_id, body): return await self._send("PUT", token, f"/api/attendance/attendance-groups/{group_id}", body)
    async def delete_group_version(self, token, group_id, effective_from): return await self._send("DELETE", token, f"/api/attendance/attendance-groups/{group_id}/version?{_version_query(effective_from)}")
    async def delete_shift_version(self, token, shift_id, effective_from): return await self._send("DELETE", token, f"/api/attendance/shifts/{shift_id}/version?{_version_query(effective_from)}")
    async def create_group(self, token, body): return await self._send("POST", token, "/api/attendance/attendance-groups", body)
    async def preview_shift_update(self, token, shift_id, body): return await self._send("POST", token, f"/api/attendance/shifts/{shift_id}/update/preview", body)
    async def update_shift(self, token, shift_id, body): return await self._send("PUT", token, f"/api/attendance/shifts/{shift_id}", body)
    async def create_shift(self, token, body): return await self._send("POST", token, "/api/attendance/shifts", body)
    async def update_settings(self, token, body): return await self._send("PUT", token, "/api/attendance/settings", body)
    async def update_request_policy(self, token, policy_id, body): return await self._send("PUT", token, f"/api/attendance/request-policies/{policy_id}", body)
    async def preview_termination(self, token, employee_id, leave_date): return await self._get(token, f"/api/attendance/employees/{employee_id}/termination/preview", {"leaveDate": leave_date})
    async def terminate(self, token, employee_id, body): return await self._send("POST", token, f"/api/attendance/employees/{employee_id}/termination", body)
    async def preview_schedule_overrides(self, token, body): return await self._send("POST", token, "/api/attendance/schedule-overrides/batch/preview", body)
    async def create_schedule_overrides(self, token, body): return await self._send("POST", token, "/api/attendance/schedule-overrides/batch", body)
    async def create_calendar(self, token, body): return await self._send("POST", token, "/api/attendance/holiday-calendars", body)
    async def preview_calendar_entries(self, token, calendar_id, body): return await self._send("POST", token, f"/api/attendance/holiday-calendars/{calendar_id}/entries/preview", body)
    async def replace_calendar_entries(self, token, calendar_id, body): return await self._send("PUT", token, f"/api/attendance/holiday-calendars/{calendar_id}/entries", body)
    async def recalculate_period(self, token, code, employee_ids): return await self._send("POST", token, f"/api/attendance/periods/{code}/recalculate", {"employeeIds": employee_ids})
    async def get_run(self, token, run_id): return await self._get(token, f"/api/attendance/recalculation-runs/{run_id}")
    async def summarize_period(self, token, code): return await self._send("POST", token, f"/api/attendance/periods/{code}/summarize")

    async def post_form(self, token: str, path: str, fields: dict[str, Any]) -> Any:
        # 后端的纠正提交端点吃 multipart/form-data（要带证明文件），不是 JSON；httpx 只有传了 files= 才会走
        # multipart 编码，每个字段包成 (None, 值) 的“文件”就能得到普通表单字段，不用手工拼 boundary
        self._client.cookies.clear()
        files = [(k, (None, _form_value(v))) for k, v in fields.items() if v is not None]
        response = await self._client.post(path, files=files, headers={"Authorization": f"Bearer {token}"})
        _check(response)
        return response.json() if response.content else None

    async def preview_correction(self, token, body): return await self._send("POST", token, "/api/attendance/corrections/preview", body)
    async def create_correction(self, token, fields): return await self.post_form(token, "/api/attendance/corrections", fields)
    async def list_corrections_by_employee(self, token, employee_id, from_, to):
        return await self._get(token, f"/api/attendance/corrections/by-employee/{employee_id}", {"from": from_, "to": to})
    async def preview_bulk_makeup_entries(self, token, code, body): return await self._send("POST", token, f"/api/attendance/periods/{code}/bulk-makeup/preview-entries", body)
    async def import_bulk_makeup_entries(self, token, code, body): return await self._send("POST", token, f"/api/attendance/periods/{code}/bulk-makeup/import-entries", body)
    async def preview_confirm(self, token, body): return await self._send("POST", token, "/api/attendance/corrections/confirm/preview", body)
    async def confirm(self, token, body): return await self._send("POST", token, "/api/attendance/corrections/confirm", body)
    async def preview_correction_revoke(self, token, correction_id): return await self._send("POST", token, f"/api/attendance/corrections/{correction_id}/revoke/preview")
    async def revoke_correction(self, token, correction_id, body): return await self._send("POST", token, f"/api/attendance/corrections/{correction_id}/revoke", body)
    async def preview_revoke_confirmations(self, token, body): return await self._send("POST", token, "/api/attendance/corrections/confirm/revoke/preview", body)
    async def revoke_confirmations(self, token, body): return await self._send("POST", token, "/api/attendance/corrections/confirm/revoke", body)

    async def get_active_bulk_import(self, token: str) -> dict | None:
        return await self._get(token, "/api/attendance/bulk-imports/active")

    async def get_import_batch(self, token: str, batch_id: str) -> dict:
        """一份导入报告：计数与逐行结果（失败、提醒、跳过）。"""
        return await self._get(token, f"/api/attendance/imports/{batch_id}")

    async def get_bulk_import(self, token: str, task_id: str) -> dict:
        return await self._get(token, f"/api/attendance/bulk-imports/{task_id}")

    async def list_bulk_imports(self, token: str, max_results: int) -> list[dict]:
        return (await self._get(token, "/api/attendance/bulk-imports", {"MaxResultCount": max_results, "SkipCount": 0}))["items"]

    async def create_bulk_import(self, token: str, files: list[OutgoingFile], month: str) -> dict:
        # 重算勾选不在这里传：multipart 表达不了「显式空列表」，省略时后端按所属月份取默认，要改在预览阶段用 PUT options
        self._client.cookies.clear()
        parts: list[tuple[str, tuple]] = [("Files", (f.name, f.content, f.content_type)) for f in files]
        parts += [("Month", (None, f"{month}-01")), ("StartImmediately", (None, "false")), ("Source", (None, "Mcp"))]
        response = await self._client.post("/api/attendance/bulk-imports", files=parts, headers={"Authorization": f"Bearer {token}"}, timeout=120.0)
        _check(response)
        return response.json()

    async def update_bulk_import_options(self, token: str, task_id: str, month: str | None, periods: list[str]) -> dict:
        return await self._request("PUT", token, f"/api/attendance/bulk-imports/{task_id}/options",
                                   {"month": f"{month}-01" if month else None, "recalculatePeriods": periods})

    async def update_bulk_import_item(self, token: str, task_id: str, item_id: str, excluded: bool) -> dict:
        return await self._request("PUT", token, f"/api/attendance/bulk-imports/{task_id}/items/{item_id}", {"excluded": excluded})

    async def start_bulk_import(self, token: str, task_id: str) -> dict:
        return await self._request("POST", token, f"/api/attendance/bulk-imports/{task_id}/start")

    async def discard_bulk_import(self, token: str, task_id: str) -> dict:
        return await self._request("POST", token, f"/api/attendance/bulk-imports/{task_id}/discard")

    async def _request(self, method: str, token: str, path: str, json: Any = None) -> Any:
        self._client.cookies.clear()
        response = await self._client.request(method, path, json=json, headers={"Authorization": f"Bearer {token}"})
        _check(response)
        return response.json() if response.content else None

    async def all_punches(self, token: str, employee_id: str, from_: str, to: str) -> list[dict]:
        """某人区间内（租户本地日期，含两端）的全部原始打卡，不论归没归入哪一天；totalCount 可能在翻页间变化，所以空页也终止。"""
        items: list[dict] = []
        while True:
            params = {"EmployeeId": employee_id, "From": from_, "To": to, "MaxResultCount": _PUNCH_PAGE, "SkipCount": len(items), "Sorting": "punchTimeUtc"}
            body = await self._get(token, "/api/attendance/punches", params)
            page = body["items"]
            items.extend(page)
            if not page or len(items) >= body["totalCount"]:
                return items

    async def list_punches(self, token: str, employee_id: str, from_: str, to: str, max_results: int = 200) -> list[dict]:
        params = {"EmployeeId": employee_id, "From": from_, "To": to, "MaxResultCount": max_results}
        return (await self._get(token, "/api/attendance/punches", params))["items"]


def _form_value(v: Any) -> str:
    return "true" if v is True else "false" if v is False else str(v)


def _filename(response: httpx.Response, path: str) -> str:
    disposition = response.headers.get("content-disposition", "")
    for part in disposition.split(";"):
        part = part.strip()
        if part.lower().startswith("filename*="):
            value = part.split("=", 1)[1].strip()
            if "''" in value:
                value = value.split("''", 1)[1]
            return urllib.parse.unquote(value)
    for part in disposition.split(";"):
        part = part.strip()
        if part.lower().startswith("filename="):
            return part.split("=", 1)[1].strip().strip('"')
    return path.rsplit("/", 1)[-1]


def _error_code(response: httpx.Response) -> str | None:
    try:
        return response.json()["error"].get("code")
    except (ValueError, KeyError, AttributeError, TypeError):
        return None


def _error_message(response: httpx.Response) -> str:
    """输入校验失败时 message 只有一句「请求无效」，具体哪一项超了范围在 validationErrors 里，一并带上。"""
    try:
        error = response.json()["error"]
        message = error.get("message") or f"后端返回 {response.status_code}"
        details = [v.get("message") for v in error.get("validationErrors") or [] if isinstance(v, dict) and v.get("message")]
        return message + ("：" + "；".join(details) if details else "")
    except (ValueError, KeyError, AttributeError, TypeError):
        return f"后端返回 {response.status_code}"


def _check(response: httpx.Response) -> None:
    """ABP 把本模块的 BusinessException 映射成带 Attendance: 错误码的 403；其余 403（含 ABP 自己的授权失败码）都是没有权限。"""
    if response.status_code == 401:
        raise Unauthorized(401, None, "令牌无效或已过期")
    if response.status_code == 403:
        code = _error_code(response)
        if code and code.startswith("Attendance:"):
            raise BackendError(403, code, _error_message(response))
        raise Forbidden(403, code, "没有这个操作的权限")
    if 300 <= response.status_code < 400:
        raise BackendError(response.status_code, None, "后端把请求重定向了（通常是鉴权或防伪校验没过）")
    if response.status_code >= 400:
        raise BackendError(response.status_code, _error_code(response), _error_message(response))
