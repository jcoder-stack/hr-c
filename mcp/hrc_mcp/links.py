"""每条工具结果结尾的「进入工作台」链接：按这次查的内容挑主站上最相关的页，没有就回首页。"""
import re

_CODE = re.compile(r"^\d{4}-\d{2}$")
# 周期工作台下有专页的工具
_PERIOD_PAGES = {"hrc_list_period_issues": "issues", "hrc_list_setup_issues": "setup-issues", "hrc_list_adjusted_requests": "adjusted",
                 "hrc_list_pending_requests": "pending-requests"}
HOME = "/home"


def _period(arguments: dict, structured: dict) -> str | None:
    candidates = [structured.get("period"), arguments.get("period")]
    periods = arguments.get("periods")
    if isinstance(periods, list) and len(periods) == 1:
        candidates.append(periods[0])
    return next((c.strip() for c in candidates if isinstance(c, str) and _CODE.match(c.strip())), None)


def _employee_id(structured: dict) -> str | None:
    emp = structured.get("employee")
    return (emp.get("employeeId") or emp.get("id")) if isinstance(emp, dict) else None


def workbench_path(tool: str, arguments: dict, structured: dict | None) -> str:
    s = structured or {}
    if tool == "hrc_bulk_import" and s.get("taskId"):
        return f"/imports/bulk/{s['taskId']}"
    code = _period(arguments, s)
    if not code:
        return HOME
    if _employee_id(s):
        return f"/periods/{code}/employees/{_employee_id(s)}"
    if tool in _PERIOD_PAGES:
        return f"/periods/{code}/{_PERIOD_PAGES[tool]}"
    return f"/periods/{code}"


def link_line(url: str) -> str:
    return f"\n\n[进入工作台]({url})"
