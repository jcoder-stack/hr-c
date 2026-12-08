from . import ChangeKind, PreviewResult, register, resolve
from .render import render_batch


async def preview_batch(api, token, p, periods):
    emps = await resolve.employees(api, token, list(p.get("employees") or []))
    grp = await resolve.group(api, token, p["attendance_group"])
    body = {"employeeIds": [e["id"] for e in emps], "attendanceGroupId": grp["id"], "effectiveDate": p["effective_date"], "expiryDate": p.get("expiry_date"),
            "closeExistingManual": bool(p.get("close_existing_manual", True))}
    text, s = render_batch(await api.preview_batch(token, body), periods)
    return PreviewResult(f"给 {'、'.join(e['name'] for e in emps)} 手工指定考勤组「{grp['name']}」（手工分配压过一切规则）。" + text, s, body, blocked=bool(s["rejected"]))


async def execute_batch(api, token, payload):
    return await api.create_batch(token, payload)


register(ChangeKind("assignment_batch", "Attendance.Assignments.Create", preview_batch, execute_batch,
                    "employees[], attendance_group, effective_date, expiry_date?, close_existing_manual?（默认 true）"))
