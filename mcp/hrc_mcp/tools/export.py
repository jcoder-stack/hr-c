from typing import Any

from ..backend import BackendError, HrcApi
from ..changes.resolve import ResolveError
from ..changes.resolve import department as resolve_department
from ..changes.resolve import employee as resolve_employee
from ..changes.resolve import group as resolve_group
from ..download_store import DownloadEntry, DownloadStore
from ..text import four_parts
from . import ToolOutcome, ToolSpec
from ..periods import completeness_text, data_completeness, local_time, stale_reasons
from .find_employee import _account
from .evidence_common import who
from .period_issues import STATUS_BY_LABEL, TYPE_BY_LABEL

DESCRIPTION = (
    "导出月报（xlsx 双 sheet 或 csv 汇总，可按部门 / 考勤组 / 单人筛）、异常清单（Excel，按与 hrc_list_period_issues 同样的 department / group / employee / types / reviewed / status 筛）、"
    "配置问题、纠正记录（这两类是整月全部的 CSV，可用 Excel 打开，不能筛），"
    "排班异常（Excel：本周期到今天「没排班有打卡」与「班次与打卡不符」两类，按考勤组汇总；「没排班有打卡」一行一人天，带状态（待处理 / 已核对不改）、核对原因与核对人；"
    "「班次与打卡不符」一人一行；另有逐天明细与说明；"
    "按周期导，不能筛；HR 要把排班有问题的人发给部门长核对时用它），"
    "返回一个 10 分钟内一次性的下载链接；数字过时的月份会先说明。文件不经过对话。"
    "异常导出固定是 Excel，format 不起作用；筛选写法与结果回显一致，没筛就是全公司整月。"
    "不要用它看数字（用 hrc_get_employee_period / hrc_list_period_issues），也不要用它导原始接口数据（用 hrc_query_api）。"
)

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "period": {"type": "string", "description": "周期编码，如 2026-08"},
        "kind": {"type": "string", "enum": ["月报", "异常", "配置问题", "纠正记录", "排班异常", "monthly", "issues", "setup_issues", "corrections", "schedule_anomalies"],
                "description": "导出什么，默认月报"},
        "format": {"type": "string", "enum": ["xlsx", "csv"], "description": "月报可选 xlsx / csv，默认 xlsx；异常固定是 Excel，传了也不起作用；配置问题、纠正记录目前只有 CSV，传 xlsx 也给 CSV 并说明"},
        "department": {"type": "string", "description": "按部门筛，名字或路径，含下级；月报与异常有效；异常按员工当天所在部门"},
        "group": {"type": "string", "description": "按考勤组筛，名字；月报与异常有效"},
        "employee": {"type": "string", "description": "只导这个人，姓名或企微账号；月报与异常有效"},
        "types": {"type": "array", "items": {"type": "string", "enum": list(TYPE_BY_LABEL)}, "description": "只对异常有效：只导命中这些类型的天，与 hrc_list_period_issues 同义"},
        "reviewed": {"type": "boolean", "description": "只对异常有效：只导已复核或未复核的天"},
        "status": {"type": "string", "enum": list(STATUS_BY_LABEL), "description": "只对异常有效：补卡是否还来得及"},
    },
}

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "outcome": {"type": "string", "description": "ok 给了下载链接"},
        "kind": {"type": "string"},
        "period": {"type": "string"},
        "filters": {"type": "object", "description": "生效的筛选与文件格式；部门写路径、考勤组写名字、员工写「姓名（账号）」；异常另有 types、reviewed、status"},
        "stale": {"type": "boolean"},
        "staleReasons": {"type": "array", "items": {"type": "string"}},
        "closed": {"type": "boolean"},
        "scope": {"type": "object"},
        "dataCompleteness": {"type": ["object", "null"], "description": "异常导出时：本周期数据齐备度（与 hrc_get_period_status 同义）"},
        "downloadUrl": {"type": "string"},
        "expiresInSeconds": {"type": "integer"},
        "oneShot": {"type": "boolean"},
    },
}

# build_app 每次起服务都会重新赋值这两个模块属性；测试直接赋值即可，不经过 build_app
STORE: DownloadStore | None = None
RESOURCE_URL: str = ""
# 与 DownloadStore 默认的有效期一致，写进给 HR 的「10 分钟内有效」
LINK_SECONDS = 600


def issue_link(entry: DownloadEntry) -> str:
    """登记一次性下载并给出链接；导出与预览附带的明细文件共用这一个 store 和下载路由。"""
    assert STORE is not None  # build_app 未注入就调用是接线错误，不该悄悄用一个空 store
    return f"{RESOURCE_URL.rstrip('/')}/download/{STORE.issue(entry)}"

_KIND_BY_ARG = {"月报": "monthly", "monthly": "monthly", "异常": "issues", "issues": "issues",
               "配置问题": "setup_issues", "setup_issues": "setup_issues", "纠正记录": "corrections", "corrections": "corrections",
               # 「排班与打卡名单」「打卡名单」是 HR 的叫法，同一份文件
               "排班异常": "schedule_anomalies", "schedule_anomalies": "schedule_anomalies", "排班与打卡名单": "schedule_anomalies", "打卡名单": "schedule_anomalies"}
_KIND_NAME = {"monthly": "月报", "issues": "异常", "setup_issues": "配置问题", "corrections": "纠正记录"}
_FILTER_NAME = {"department": "部门", "group": "考勤组", "employee": "员工"}
async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    code = str(arguments.get("period", "")).strip()
    if not code:
        return ToolOutcome("必须给 period（周期编码，如 2026-08）", {"outcome": "bad_input"}, is_error=True)
    if _KIND_BY_ARG.get(str(arguments.get("kind") or "").strip()) == "schedule_anomalies":
        # 只能导整期全公司：带了筛选还照导，HR 会把全公司的名单当成某个部门的转出去
        if any(str(arguments.get(k) or "").strip() for k in ("department", "group", "employee")) or arguments.get("types"):
            return ToolOutcome("排班异常只能导本周期到今天的全公司名单，不能按部门 / 考勤组 / 员工筛；要看某个部门，导出后在 Excel 里按部门列筛选",
                               {"period": code, "outcome": "bad_input", "kind": "schedule_anomalies"}, is_error=True)
        return await _schedule_anomalies(api, token, code)

    kind_arg = str(arguments.get("kind") or "月报").strip()
    kind = _KIND_BY_ARG.get(kind_arg)
    if kind is None:
        return ToolOutcome(f"没有叫「{kind_arg}」的导出类型；可选：月报 / 异常 / 配置问题 / 纠正记录 / 排班异常", {"period": code, "outcome": "bad_kind"}, is_error=True)
    kind_name = _KIND_NAME[kind]

    format_arg = arguments.get("format")
    if format_arg and format_arg not in ("xlsx", "csv"):
        return ToolOutcome(f"没有「{format_arg}」这种格式；可选：xlsx / csv", {"period": code, "outcome": "bad_format"}, is_error=True)
    wanted = {k: str(arguments[k]).strip() for k in _FILTER_NAME if str(arguments.get(k) or "").strip()}
    if kind not in ("monthly", "issues") and wanted:
        return ToolOutcome(f"{kind_name}导出只能导整月全部，不能按部门 / 考勤组 / 员工筛；department / group / employee 只对月报和异常有效",
                           {"period": code, "outcome": "bad_input"}, is_error=True)
    types_arg = arguments.get("types") or []
    reviewed = arguments.get("reviewed")
    status_arg = arguments.get("status")
    if kind != "issues" and (types_arg or reviewed is not None or status_arg):
        return ToolOutcome("types / reviewed / status 只对异常导出有效", {"period": code, "outcome": "bad_input"}, is_error=True)
    issue_types: list[str] = []
    for want in types_arg:
        en = TYPE_BY_LABEL.get(want)
        if en is None:
            return ToolOutcome(f"没有叫「{want}」的异常类型；可选：{'、'.join(TYPE_BY_LABEL)}", {"period": code, "outcome": "bad_type"}, is_error=True)
        issue_types.append(en)
    status_en = None
    if status_arg:
        status_en = STATUS_BY_LABEL.get(status_arg)
        if status_en is None:
            return ToolOutcome(f"没有叫「{status_arg}」的补卡状态；可选：{'、'.join(STATUS_BY_LABEL)}", {"period": code, "outcome": "bad_status"}, is_error=True)
    # 配置问题与纠正记录后端只出 CSV；要 xlsx 也照导 CSV 并说明，不让 HR 卡在报错上。异常固定 Excel
    file_format = (format_arg or "xlsx") if kind == "monthly" else "xlsx" if kind == "issues" else "csv"
    if kind == "issues":
        csv_note = "异常导出固定是 Excel，format 不起作用。" if format_arg else ""
    else:
        csv_note = f"{kind_name}导出目前是 CSV，可以用 Excel 打开。" if kind != "monthly" and format_arg == "xlsx" else ""

    echo_parts: list[str] = []
    filters_structured: dict[str, Any] = {"department": None, "group": None, "employee": None, "format": file_format}
    if kind == "issues":
        filters_structured.update({"types": types_arg or None, "reviewed": reviewed, "status": status_arg})
    department = group = employee = None
    try:
        if "department" in wanted:
            department = await resolve_department(api, token, wanted["department"])
            filters_structured["department"] = department.get("path") or department.get("name")
            echo_parts.append(f"部门 {filters_structured['department']}")
        if "group" in wanted:
            group = await resolve_group(api, token, wanted["group"])
            filters_structured["group"] = group.get("name")
            echo_parts.append(f"考勤组 {group.get('name')}")
        if "employee" in wanted:
            employee = await resolve_employee(api, token, wanted["employee"])
            filters_structured["employee"] = who(employee.get("name"), _account(employee))
            echo_parts.append(f"员工 {filters_structured['employee']}")
    except ResolveError as err:
        return ToolOutcome(str(err), {"period": code, "outcome": "unresolved"}, is_error=True)

    if kind == "monthly" and file_format == "csv":
        echo_parts.append("格式 csv")
    if types_arg:
        echo_parts.append("类型 " + "、".join(types_arg))
    if reviewed is not None:
        echo_parts.append("已复核" if reviewed else "未复核")
    if status_arg:
        echo_parts.append(f"补卡 {status_arg}")

    try:
        workbench = await api.get_period(token, code)
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}（周期 {code}）", {"period": code, "outcome": "error"}, is_error=True)

    closed = workbench.get("status") in (1, "Closed")
    reasons = stale_reasons(workbench)

    if kind == "monthly":
        path = f"/api/attendance/periods/{code}/export"
        params: list[tuple[str, Any]] = [("Format", file_format), ("IncludeSubDepartments", "true")]
        if department:
            params.append(("DepartmentIds", department["id"]))
        if group:
            params.append(("AttendanceGroupId", group["id"]))
        if employee:
            params.append(("EmployeeId", employee["id"]))
        summarized_employees = workbench.get("summarizedEmployees") or 0
        summarized_at = local_time(workbench.get("summarizedAtUtc"))
        filtered = bool(employee or department or group)
        if filtered:
            # 筛了人/部门/考勤组之后，「汇总 N 人」是全期人数，跟导出的范围对不上，容易让 HR 以为导出的是全员
            filter_desc = []
            if employee:
                filter_desc.append(f"员工 {employee.get('name')}")
            if department:
                filter_desc.append(f"部门 {department.get('path') or department.get('name')}（含下级）")
            if group:
                filter_desc.append(f"考勤组 {group.get('name')}")
            scope_text = f"范围：{'，'.join(filter_desc)}（月报汇总于 {summarized_at}）"
        else:
            scope_text = f"范围：汇总 {summarized_employees} 人（{summarized_at}）"
        scope_structured = {"summarizedEmployees": summarized_employees, "summarizedAtUtc": workbench.get("summarizedAtUtc"), "filtered": filtered}
    elif kind == "issues":
        path = f"/api/attendance/periods/{code}/issues/export"
        params = [("IncludeSubDepartments", "true")]
        if department:
            params.append(("DepartmentId", department["id"]))
        if group:
            params.append(("AttendanceGroupId", group["id"]))
        if employee:
            params.append(("EmployeeId", employee["id"]))
        if reviewed is not None:
            params.append(("Reviewed", "true" if reviewed else "false"))
        if status_en:
            params.append(("Status", status_en))
        params += [("IssueTypes", t) for t in issue_types]
        dc = data_completeness(workbench)
        # 过时原因上面已单独说过，这里只补导入齐备度
        completeness = completeness_text({**dc, "stale": False})
        shown = "，".join(echo_parts)
        scope_text = f"范围：{shown or '全公司整月'}的异常清单（概况、按类型、逐日明细、说明四张表）" + (f"\n{completeness}" if completeness else "")
        # 整期的异常天数 / 人数与筛选后的范围对不上，筛了就不给
        scope_structured = {"filtered": bool(echo_parts)}
        if not echo_parts:
            scope_structured.update({"issueDays": workbench.get("issueDays") or 0, "issueEmployees": workbench.get("issueEmployees") or 0})
    elif kind == "setup_issues":
        path = f"/api/attendance/periods/{code}/setup-issues/export"
        params = []
        setup_total = sum((workbench.get("setupIssues") or {}).values())
        scope_text = f"范围：配置问题 {setup_total} 个"
        scope_structured = {"setupIssuesTotal": setup_total}
    else:
        # 纠正记录没有便宜的计数接口可读，不为了凑一个数字多打一次后端
        path = f"/api/attendance/corrections/export/{code}"
        params = []
        scope_text = "范围：本月全部纠正记录"
        scope_structured = {}

    if closed:
        stale_text = f"{code} 已封账，导出的是封账快照。"
    elif reasons:
        stale_text = f"**{code} 的数字可能已过时**：" + "；".join(reasons) + "。导出的是旧数字；要新的先用 hrc_recalculate 重算。"
    else:
        stale_text = f"{code} 的数字是新的（最近一次汇总之后没有改配置、没有导入）。"

    link = issue_link(DownloadEntry(user_id=None, kind=kind, path=path, params=params, access_token=token, issued_at=0.0))

    echo = f"导出{kind_name}：{code}" + ("，" + "，".join(echo_parts) if echo_parts else "")
    conclusion = f"{csv_note}{stale_text} {scope_text}"
    basis = "文件由后端现生成、经 MCP 直接转给浏览器，不进对话、不落盘。链接 10 分钟内有效、只能用一次；用过或过期就回来重新导出。"
    next_step = f"下载：{link}"

    structured = {
        "outcome": "ok", "kind": kind, "period": code, "filters": filters_structured,
        "stale": bool(reasons) and not closed, "staleReasons": reasons, "closed": closed,
        "scope": scope_structured, "downloadUrl": link, "expiresInSeconds": LINK_SECONDS, "oneShot": True,
    }
    if kind == "issues":
        structured["dataCompleteness"] = dc
    return ToolOutcome(four_parts(echo, conclusion, basis, next_step), structured)


async def _schedule_anomalies(api: HrcApi, token: str, code: str) -> ToolOutcome:
    try:
        summary = await api.schedule_anomaly_summary(token, code)
    except BackendError as err:
        return ToolOutcome(f"排班异常名单没导出：{err.message}", {"period": code, "outcome": "error", "kind": "schedule_anomalies"}, is_error=True)
    counts = {k: summary.get(k) or 0 for k in ("people", "offSchedulePeople", "offScheduleReviewedPeople", "shiftMismatchPeople")}
    link = issue_link(DownloadEntry(user_id=None, kind="schedule_anomalies", path=f"/api/attendance/periods/{code}/schedule-anomalies/export",
                                    params=[], access_token=token, issued_at=0.0))
    echo = f"导出 {code} 排班异常名单（本周期到今天）"
    # 后端的 people 与 offSchedulePeople 只算待处理的天；已核对不改的人天文件里也列，人数单独说，免得「0 人」配上一整张表
    conclusion = (f"排班异常待处理共 {counts['people']} 人：没排班有打卡待处理 {counts['offSchedulePeople']} 人"
                  f"（另有已核对不改 {counts['offScheduleReviewedPeople']} 人），班次与打卡不符 {counts['shiftMismatchPeople']} 人"
                  "（同一人两类都有只算一人）。文件里有按考勤组汇总、「没排班有打卡」一行一人天（带状态、核对原因、核对人，已核对不改的也列）、"
                  "「班次与打卡不符」一人一行、逐天明细和说明。")
    basis = "文件由后端现生成、经 MCP 直接转给浏览器，不进对话、不落盘。链接 10 分钟内有效、只能用一次；用过或过期就回来重新导出。"
    structured = {"outcome": "ok", "kind": "schedule_anomalies", "period": code, "scope": counts,
                  "downloadUrl": link, "expiresInSeconds": LINK_SECONDS, "oneShot": True}
    return ToolOutcome(four_parts(echo, conclusion, basis, f"下载：{link}"), structured)


SPEC = ToolSpec(name="hrc_export", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Periods.Export", handler=run)
