from ..backend import BackendError, HrcApi
from ..labels import label
from ..text import four_parts
from . import ToolOutcome, ToolSpec

ENUM_NAMES = ["NoAssignment", "UnknownRuleName", "AssignmentGap", "NoSchedule", "ScheduleBlocked", "ScheduleStale", "AssignmentRuleMismatch", "RuleConflict",
              "LeftWithoutLeaveDate", "RosterGroupUnmatched", "NotInRoster", "UnboundAccountSkipped", "PunchAfterLeave",
              "RosterActiveNotInContacts", "ContactNotOnRoster", "IgnoredRuleName", "LeaveToConfirm"]
BY_LABEL = {label("setup_issue", n): n for n in ENUM_NAMES}

DESCRIPTION = (
    "列出某个月的配置层面问题：没分配考勤组的人、分配断档、缺排班、规则冲突、企微规则名对不上、花名册相关的不一致等，按类型分组、逐人列出。"
    "这些是 HR 要去改配置的事，不是打卡异常——问「谁迟到 / 缺卡」用 hrc_list_period_issues；问某人为什么在某个组用 hrc_describe_config。"
)
INPUT_SCHEMA = {"type": "object", "properties": {
    "period": {"type": "string", "description": "周期编码，如 2026-08"},
    "type": {"type": "string", "description": "只看一类：无分配 / 规则名未知 / 分配断档 / 缺排班 / 排班解析失败 / 排班已过期 / 企微规则与分配不一致 / 规则冲突 / 离职无日期 / "
                                              "花名册考勤组找不到 / 不在当月花名册 / 有暂存行未处理的账号 / 离职后仍有打卡 / 花名册在职但企微没有 / 企微有但对不上花名册 / 规则登记为忽略 / 离职待确认"},
    "department": {"type": "string", "description": "只看某个部门（含下级），按名字"}}, "required": ["period"]}
OUTPUT_SCHEMA = {"type": "object", "properties": {"period": {"type": "string"}, "total": {"type": "integer"}, "probeFailed": {"type": "boolean"},
                 "groups": {"type": "array", "items": {"type": "object"}}, "outcome": {"type": "string"}}}


def _extra(row: dict) -> str:
    t = label("setup_issue", row.get("type"))
    if t in ("分配断档", "缺排班", "无分配") and row.get("gapFrom"):
        return f"{row['gapFrom']} 至 {row.get('gapTo') or '（开口）'}，缺 {row.get('missingDays', 0)} 天"
    if t == "企微规则与分配不一致":
        base = f"企微规则「{row.get('ruleName')}」，系统实际「{row.get('assignedGroupName')}」"
        source = row.get("assignedSource")
        if source is not None and label("assignment_source", source) == "花名册":
            base += "，以花名册为准，企微所属规则配错了"
        return base
    if t == "规则冲突":
        return "；".join(f"「{r.get('targetName')}」→{r.get('attendanceGroupName')}(优先级 {r.get('priority')})" for r in row.get("conflictingRules") or [])
    if t == "花名册考勤组找不到":
        roster_group = row.get("rosterGroupName")
        if roster_group:
            return f"花名册原文「{roster_group}」，系统里找不到匹配的考勤组"
        return "当月没有花名册来源的生效分配，也取不到花名册原文（非该员工最后出现的花名册月份）"
    if t == "不在当月花名册":
        span = f"，日期 {row['gapFrom']}～{row.get('gapTo') or '（开口）'}" if row.get("gapFrom") else ""
        days = row.get("missingDays", 0)
        employed = f"；当月在职 {days} 天" if days else "；当月没有在职天数但有打卡"
        return f"当月花名册里没有此人（从未出现在花名册上，或最后出现的花名册月份早于本月）{span}{employed}；在职的请补花名册或登记离职日期"
    if t == "有暂存行未处理的账号":
        pending = row.get("pendingRowCount", 0)
        seen = "、".join(row.get("seenNames") or [])
        return f"暂存 {pending} 行未处理" + (f"，见过姓名「{seen}」" if seen else "")
    if t == "离职后仍有打卡":
        return (f"离职日期（以 HR 花名册为准）之后仍有 {row.get('missingDays', 0)} 天打卡，日期 {row.get('gapFrom')}～{row.get('gapTo')}；"
                "请核对离职日期是否填错，或这些打卡是否属于别人")
    if t == "离职待确认":
        return (f"企微打卡接口查不到账号，暂定离职日期 {row.get('gapFrom')}，{row.get('gapTo')} 发现；"
                "实际离职可能更早，请登记准确的离职日期或导入写明离职日期的花名册，人还在职就核对企微账号")
    return ""


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    code = str(arguments.get("period", "")).strip()
    want = (arguments.get("type") or "").strip()
    enum_name = BY_LABEL.get(want) or (want if want in ENUM_NAMES else None)
    if want and not enum_name:
        return ToolOutcome(f"没有叫「{want}」的配置问题类型；可选：{'、'.join(BY_LABEL)}", {"period": code, "outcome": "bad_type"}, is_error=True)
    dept_id = None
    try:
        dept_name = (arguments.get("department") or "").strip()
        if dept_name:
            hits = await api.list_departments(token, dept_name)
            if not hits:
                return ToolOutcome(four_parts(f"{code} / 部门「{dept_name}」", "没有这个部门。", "按名字查过部门表。", "确认部门名，或不带部门再查。"), {"period": code, "outcome": "no_department"})
            if len(hits) > 1:
                return ToolOutcome(four_parts(f"{code} / 部门「{dept_name}」", f"有 {len(hits)} 个部门叫这个名字，我不替你挑：" + "、".join(h.get("name", "") for h in hits),
                                              "同名部门。", "说清完整路径或换个更具体的名字。"), {"period": code, "outcome": "ambiguous_department"})
            dept_id = hits[0]["id"]
        body = await api.list_setup_issues(token, code, issue_type=enum_name, department_id=dept_id)
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}（周期 {code}）", {"period": code, "outcome": "error"}, is_error=True)

    groups: dict[str, list] = {}
    for row in body.get("items", []):
        groups.setdefault(label("setup_issue", row.get("type")), []).append({
            "employeeId": row.get("employeeId"), "name": row.get("employeeName"), "department": row.get("departmentName"),
            "weComAccount": row.get("weComAccount"), "detail": _extra(row), "conflictingRules": row.get("conflictingRules") or []})
    structured = {"period": code, "total": sum(len(v) for v in groups.values()), "probeFailed": bool(body.get("probeFailed")),
                  "groups": [{"type": k, "count": len(v), "items": v} for k, v in groups.items()], "outcome": "ok"}
    probe = "排班探测失败，排班类问题（排班解析失败 / 排班已过期）的计数不完整。" if structured["probeFailed"] else ""
    if structured["total"] == 0:
        return ToolOutcome(four_parts(f"{code}" + (f" / {want}" if want else "") + (f" / {dept_name}" if dept_id else ""),
                                      "这个月没有配置问题。" + probe, "配置巡检结果为空。", "可以直接看月报。"), structured)
    lines = []
    for g in structured["groups"]:
        lines.append(f"{g['type']}（{g['count']} 人）")
        for it in g["items"]:
            if it["employeeId"] is None:
                who = f"企微账号 {it['weComAccount']}（未绑定员工）"
            else:
                who = f"{it['name']} / {it['weComAccount'] or '无企微账号'} / {it['department'] or '无部门'}"
            lines.append(f"  - {who}" + (f" —— {it['detail']}" if it["detail"] else ""))
    has_conflict = "规则冲突" in groups
    nxt = ("规则冲突要先化解：用 hrc_preview_change 让一条规则优先（assignment_rule_prioritise）、把人从规则排除（assignment_rule_exclude），或只给此人手工指定考勤组（assignment_batch）。" if has_conflict else "")
    nxt += "无分配 / 断档的人要么建分配规则，要么手工分配（assignment_batch）；企微规则名对不上要到【配置】→【企微规则对应】页登记或改对应的考勤组。"
    return ToolOutcome(four_parts(f"{code}" + (f" / {want}" if want else "") + (f" / {dept_name}" if dept_id else ""),
                                  f"共 {structured['total']} 个配置问题，{len(groups)} 类。" + probe, "\n".join(lines), nxt), structured)


SPEC = ToolSpec(name="hrc_list_setup_issues", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA, permission="Attendance.Periods", handler=run)
