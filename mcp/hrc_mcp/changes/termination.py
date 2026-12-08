from ..tools.find_employee import _account, _departments
from . import ChangeKind, PreviewResult, register, resolve
from .render import render_termination


async def preview_termination(api, token, p, periods):
    emp = await resolve.employee(api, token, p["employee"])
    pv = await api.preview_termination(token, emp["id"], p["leave_date"])
    text, s = render_termination(pv, {"name": emp["name"], "account": _account(emp), "departments": _departments(emp)}, p["leave_date"])
    return PreviewResult(text, s, {"employeeId": emp["id"], "body": {"leaveDate": p["leave_date"]}})


async def execute_termination(api, token, payload):
    return await api.terminate(token, payload["employeeId"], payload["body"])


register(ChangeKind("termination", "Attendance.Employees.Terminate", preview_termination, execute_termination, "employee, leave_date"))
