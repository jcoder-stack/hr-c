from datetime import date

from ..days import flags as day_flags
from ..days import minutes
from ..labels import label
from ..periods import AffectedMonths, Period, affected_months, months_in_range
from ..tools.evidence_common import who


def _d(s: str | None) -> date | None:
    return date.fromisoformat(s[:10]) if s else None


def render_months(months: AffectedMonths) -> str:
    lines = []
    if months.open:
        lines.append("可重算的未封账月份：")
        lines += [f"  {m.code}    {m.employees} 人    {m.days} 天" if m.days else f"  {m.code}" for m in months.open]
    else:
        lines.append("没有落在未封账月份里的改动。")
    if months.closed:
        lines.append("已封账、一天都不会变：" + "、".join(months.closed))
    return "\n".join(lines)


# 来源优先级手工 > 企微规则 > 花名册 > 规则：被更高来源管着的人，规则怎么改都不改变这些人实际归哪个组
_SHADOW_ADVICE = {"企微规则": "要换组改企微规则或规则对应登记，或用手工分配", "花名册": "要换组改花名册或用手工分配", "手工分配": "要换组改手工分配"}


def render_landing(changes: list[dict]) -> str:
    """停用或排除后被关掉、撤销分配的人之后归哪个组：只读后端计划行上的新组，不自己算归属；整段被更高来源压着的人不算。"""
    ended = {label("change_kind", "Close"), label("change_kind", "Delete")}
    live = [c for c in changes if not c["fullyShadowed"]]
    people = {c["employeeId"] for c in live if c["kind"] in ended}
    if not people:
        return ""
    by_group: dict[str, int] = {}
    none = 0
    for eid in people:
        landing = [c["toGroup"] for c in live if c["employeeId"] == eid and c["toGroup"]]
        if landing:
            by_group[landing[-1]] = by_group.get(landing[-1], 0) + 1
        else:
            none += 1
    parts = ["、".join(f"{g} 组 {n} 人" for g, n in by_group.items())] if by_group else []
    parts = [f"归 {parts[0]}"] if parts else []
    return "之后" + "；".join(parts + ([f"没有考勤组 {none} 人"] if none else [])) + "。"


def render_expansion(plan: dict, periods: list[Period]) -> tuple[str, dict]:
    changes = [{"employeeId": c.get("employeeId"), "name": c.get("employeeName"), "account": c.get("weComAccount"), "department": c.get("departmentName"),
                "kind": label("change_kind", c.get("kind")), "fromGroup": c.get("fromGroupName"), "toGroup": c.get("toGroupName"),
                "from": c.get("from"), "to": c.get("to"), "reason": label("change_reason", c.get("reason")),
                "shadowedBy": label("assignment_source", c["shadowedBy"]) if c.get("shadowedBy") is not None else None,
                "shadowedDays": c.get("shadowedDays") or 0,
                # 行上的区间不一定是改动的日子（关掉的行显示的是留下的那段），整段压着与否只认后端按改动日子算出的结论
                "fullyShadowed": bool(c.get("shadowedFully"))} for c in plan.get("changes") or []]
    moving = [c for c in changes if not c["fullyShadowed"]]
    conflicts = [{"employeeId": c.get("employeeId"), "name": c.get("employeeName"), "account": c.get("weComAccount"),
                  "rules": [{"ruleId": r.get("ruleId"), "target": r.get("targetName"), "group": r.get("attendanceGroupName"), "priority": r.get("priority"), "isTarget": bool(r.get("isTarget"))}
                            for r in c.get("rules") or []]} for c in plan.get("conflicts") or []]
    months = affected_months([(c["employeeId"], _d(c["from"]), _d(c["to"])) for c in moving if c.get("from")], periods)
    structured = {"created": plan.get("created", 0), "updated": plan.get("updated", 0), "closed": plan.get("closed", 0), "changes": changes, "conflicts": conflicts,
                  "overriddenMoreSpecificRules": plan.get("overriddenMoreSpecificRules", 0), "newConflictEmployees": plan.get("newConflictEmployees", 0),
                  "months": {"open": [vars(m) for m in months.open], "closed": months.closed}}
    if changes and not moving:
        structured["needsRecalculation"] = False
    revoked = sum(1 for c in changes if c["kind"] == label("change_kind", "Delete"))
    revoked_part = f"、撤销 {revoked} 条" if revoked else ""
    lines = [f"新建 {structured['created']} 条、改区间 {structured['updated']} 条、关掉 {structured['closed']} 条{revoked_part}分配，涉及 {len({c['employeeId'] for c in changes})} 人："]
    def row(c: dict) -> str:
        arrow = (f"{c['fromGroup'] or '无'} → {c['toGroup']}" if c["toGroup"] else f"关掉 {c['fromGroup'] or ''}").strip()
        partly = f"；其中 {c['shadowedDays']} 天由{c['shadowedBy']}决定" if c["shadowedBy"] and not c["fullyShadowed"] else ""
        return f"  - {c['name']} / {c['account'] or '无企微账号'}：{c['kind']}，{arrow}，{c['from']} 至 {c['to'] or '不失效'}（{c['reason']}{partly}）"
    lines += [row(c) for c in moving[:200]]
    if len(moving) > 200:
        lines.append(f"  …还有 {len(moving) - 200} 条")
    for source, advice in _SHADOW_ADVICE.items():
        held = [c for c in changes if c["fullyShadowed"] and c["shadowedBy"] == source]
        if held:
            lines.append(f"这些人由{source}决定，改这条规则不会改变这些人的组；{advice}：")
            lines += [row(c) for c in held[:200]]
            if len(held) > 200:
                lines.append(f"  …还有 {len(held) - 200} 条")
    if structured["overriddenMoreSpecificRules"]:
        lines.append(f"这次保存将整体压过 {structured['overriddenMoreSpecificRules']} 条更具体的下级部门规则。")
    if structured["newConflictEmployees"]:
        lines.append(f"保存后新增 {structured['newConflictEmployees']} 人规则冲突。")
    if conflicts:
        lines.append(f"其中 {len(conflicts)} 人同时落在别的同类规则下、优先级相同：")
        for c in conflicts:
            vs = "  vs  ".join(f"{'本规则' if r['isTarget'] else ''}「{r['target']}」→ {r['group']}(优先级 {r['priority']})" for r in c["rules"])
            lines.append(f"  - {c['name']} / {c['account'] or '无企微账号'}：{vs}")
        lines.append(f"这 {len(conflicts)} 个人不会长出任何分配 —— 等于这段时间从考勤里消失。")
    lines.append(render_months(months))
    return "\n".join(lines), structured


def render_batch(plan: dict, periods: list[Period]) -> tuple[str, dict]:
    def rows(key):
        return [{"employeeId": r.get("employeeId"), "name": r.get("employeeName"), "account": r.get("weComAccount"), "department": r.get("departmentName"),
                 "group": r.get("attendanceGroupName"), "ruleId": r.get("ruleId"), "effectiveDate": r.get("effectiveDate"), "expiryDate": r.get("expiryDate")} for r in plan.get(key) or []]
    s = {k: rows(k) for k in ("create", "truncateManual", "deleteManual", "postponeManual", "splitManual", "overrideRule", "rejected")}
    s["overrideRuleEmployeeCount"] = plan.get("overrideRuleEmployeeCount", 0)
    spans = [(r["employeeId"], _d(r["effectiveDate"]), _d(r["expiryDate"])) for r in s["create"] if r.get("effectiveDate")]
    months = affected_months(spans, periods)
    s["months"] = {"open": [vars(m) for m in months.open], "closed": months.closed}
    titles = {"create": "新建手工分配", "truncateManual": "截断已有手工分配", "deleteManual": "撤掉未生效的手工分配", "postponeManual": "推后已有手工分配", "splitManual": "拆开已有手工分配", "rejected": "被拒"}
    lines = []
    if s["rejected"]:
        lines.append("这一批不会被执行：以下的人与已有手工分配重叠且不允许截断：")
        lines += [f"  - {r['name']} / {r['account'] or '无企微账号'}：{r['effectiveDate']} 至 {r['expiryDate'] or '不失效'}" for r in s["rejected"]]
        return "\n".join(lines), s
    for key, title in titles.items():
        if key != "rejected" and s[key]:
            lines.append(f"{title} {len(s[key])} 条：")
            lines += [f"  - {r['name']} / {r['account'] or '无企微账号'} → {r['group']}，{r['effectiveDate']} 至 {r['expiryDate'] or '不失效'}" for r in s[key]]
    if s["overrideRuleEmployeeCount"]:
        # 被压住的可能是花名册分配，也可能是规则分配：没有规则 Id 的就是花名册
        roster = len({r["employeeId"] for r in s["overrideRule"] if not r.get("ruleId")})
        rule = len({r["employeeId"] for r in s["overrideRule"] if r.get("ruleId")})
        kinds = "、".join(x for x in (f"花名册 {roster} 人" if roster else "", f"规则 {rule} 人" if rule else "") if x)
        lines.append(f"会压住 {s['overrideRuleEmployeeCount']} 人现有的分配" + (f"（{kinds}）" if kinds else "") + "；那些分配本身不动，手工分配优先。")
    lines.append(render_months(months))
    return "\n".join(lines), s


def _change_lines(field_changes: list[dict]) -> str:
    return "\n".join(f"  - {c['label']}：{c['from']} → {c['to']}" for c in field_changes)


def render_config_impact(impact: dict, periods: list[Period], what: str, field_changes: list[dict] | None = None) -> tuple[str, dict]:
    """field_changes 给了就逐项列「中文名：原值 → 新值」；人话里不写后端的英文字段名，changedFields 只留在结构化结果里；影响面（人数、天数）取自后端。"""
    changed = impact.get("changedFields") or []
    s = {"changedFields": changed, "days": impact.get("days", 0), "employees": impact.get("employees", 0), "from": impact.get("from"), "to": impact.get("to"), "needsRecalculation": bool(changed)}
    head = f"{what}将改：\n{_change_lines(field_changes)}\n" if field_changes else ""
    if field_changes:
        s["fieldChanges"] = field_changes
    if not changed:
        return f"{head}{what}：这次改动不影响判定，不需要重算。", {**s, "months": {"open": [], "closed": []}}
    if s["days"] == 0:
        # 字段变了但没有已核算的天数受影响（例如没有考勤组在用的日历、只覆盖未来日期）——不是「0 人 0 天」的假重算提示
        s["needsRecalculation"] = False
        return f"{head}{what}：没有已核算的结果受影响，不需要重算。", {**s, "months": {"open": [], "closed": []}}
    months = months_in_range(_d(impact.get("from")) or date.min, _d(impact.get("to")), periods)
    s["months"] = {"open": [vars(m) for m in months.open], "closed": months.closed}
    text = f"{head}{what}：改动影响 {impact.get('from')} 至 {impact.get('to')} 之间已核算的结果，共 {s['employees']} 人、{s['days']} 天（提交后重算才会变）。\n" + render_months(months)
    return text, s


_MINUTE_FIELDS = (("absentMinutes", "旷工"), ("lateMinutes", "迟到"), ("earlyLeaveMinutes", "早退"),
                  ("leaveMinutes", "请假"), ("outingMinutes", "外出"), ("businessTripMinutes", "出差"))


def _minute_detail(fig: dict, *, include_work: bool = False, include_punch_count: bool = False) -> str:
    parts = [f"{zh} {minutes(fig.get(key))}" for key, zh in _MINUTE_FIELDS if fig.get(key)]
    if include_work and fig.get("totalWorkMinutes"):
        parts.append(f"工时 {minutes(fig.get('totalWorkMinutes'))}")
    detail = "、".join(parts)
    if include_punch_count and fig.get("punchCount") is not None:
        punch = f"打卡 {fig['punchCount']} 次"
        detail = f"{detail}，{punch}" if detail else punch
    return detail


def _day_cell(fig: dict, *, include_work: bool = False, include_punch_count: bool = False) -> str:
    names = day_flags(fig.get("issueFlags"))
    main = "、".join(names) if names else "正常"
    detail = _minute_detail(fig, include_work=include_work, include_punch_count=include_punch_count)
    return f"{main}（{detail}）" if detail else main


def _day_row(d: dict) -> str:
    before_cell, after_cell = _day_cell(d["before"]), _day_cell(d["after"])
    if before_cell == after_cell:
        # 旗标和这几类假勤分钟数都没变，但 changed=True 说明还是有别的差异（比如工时）；
        # 补上工时，不然「正常 → 正常」看着像什么都没变
        before_cell, after_cell = _day_cell(d["before"], include_work=True), _day_cell(d["after"], include_work=True)
    if before_cell == after_cell:
        # 工时也没变，唯一的差异只能是打卡次数（比如补/作废了一张不影响时长判定的卡）
        before_cell = _day_cell(d["before"], include_work=True, include_punch_count=True)
        after_cell = _day_cell(d["after"], include_work=True, include_punch_count=True)
    return f"{d['date'][5:]}：{before_cell} → {after_cell}"


def render_correction_preview(preview: dict, employee: dict) -> tuple[str, dict]:
    days = preview.get("days") or []
    changed = [d for d in days if d.get("changed")]
    s = {"days": days, "changedCount": len(changed), "suggestedDuration": preview.get("suggestedDuration"),
         "suggestedUnit": preview.get("suggestedUnit"), "totalAppliedMinutes": preview.get("totalAppliedMinutes"),
         "reviewOnly": bool(preview.get("reviewOnly"))}
    header = f"{employee['name']} / {employee['account'] or '无账号'}"
    if not changed:
        return f"{header}\n这条纠正不会改变任何一天的结果，不用提交。", s
    lines = [header] + [_day_row(d) for d in changed]
    lines.append(f"共 {len(changed)} 天有变化")
    return "\n".join(lines), s


def override_rows(plan: dict) -> list[dict]:
    """预览的逐人逐日行；group（当天所在考勤组）与 punched / punchChecked（当天是否打卡、查没查）由调用方另取后补上。"""
    return [{"employeeId": r.get("employeeId"), "employeeName": r.get("employeeName"), "weComAccount": r.get("weComAccount"), "date": r.get("date"),
             "fromKind": r.get("fromKind"), "fromShiftName": r.get("fromShiftName"), "toKind": r.get("toKind"), "toShiftName": r.get("toShiftName"),
             "changed": bool(r.get("changed")), "calculated": bool(r.get("calculated")), "closed": bool(r.get("closed")),
             "unresolved": bool(r.get("unresolved")), "group": None, "punched": None, "punchChecked": False} for r in plan.get("days") or []]


def override_side(kind, shift_name: str | None) -> str:
    text = label("day_kind", kind) if kind is not None else "无排班"
    return f"{text}（{shift_name}）" if shift_name else text


def override_status(r: dict) -> str:
    if r["unresolved"]:
        return "改不了"
    if r["closed"]:
        return "已封账"
    return "会变" if r["changed"] else "不变"


def attention_first(rows: list[dict]) -> list[dict]:
    """当天打了卡的、改不了的、已封账的排在前面，其余按原顺序。"""
    return sorted(rows, key=lambda r: 0 if r.get("punched") else 1 if r["unresolved"] else 2 if r["closed"] else 3)


def override_summary(rows: list[dict]) -> list[dict]:
    """会变的天按考勤组、从什么变成什么计人数（一人几天只算一人），人多的在前。"""
    people: dict[tuple, set] = {}
    for r in rows:
        if r["changed"] and not r["closed"]:
            key = (r["group"], override_side(r["fromKind"], r["fromShiftName"]), override_side(r["toKind"], r["toShiftName"]))
            people.setdefault(key, set()).add(r["employeeId"] or r["employeeName"])
    summary = [{"group": g, "from": f, "to": t, "people": len(ids)} for (g, f, t), ids in people.items()]
    return sorted(summary, key=lambda x: -x["people"])


def _summary_line(x: dict) -> str:
    return f"{x['group'] or '考勤组没取到'}：{x['from']} → {x['to']} {x['people']} 人"


def _public_row(r: dict) -> dict:
    return {"date": (r["date"] or "")[:10], "name": r["employeeName"], "account": r["weComAccount"],
            "from": override_side(r["fromKind"], r["fromShiftName"]), "to": override_side(r["toKind"], r["toShiftName"]),
            "status": override_status(r), "calculated": r["calculated"], "punched": r["punched"]}


def _listed_rows(rows: list[dict]) -> list[dict]:
    """文字逐条列出的行：会变、已封账、改不了的，要留意的在前；不变的只进 Excel。"""
    return attention_first([r for r in rows if r["changed"] or r["closed"] or r["unresolved"]])


def render_schedule_overrides(plan: dict, rows: list[dict], periods: list[Period], employees: list[dict]) -> tuple[str, dict]:
    listed = _listed_rows(rows)
    s = {"employees": plan.get("employees", len(employees)), "changedDays": plan.get("changedDays", 0), "unchangedDays": plan.get("unchangedDays", 0),
         "closedDays": plan.get("closedDays", 0), "calculatedDays": plan.get("calculatedDays", 0), "unresolvedDays": plan.get("unresolvedDays", 0),
         "summary": override_summary(rows), "rows": [_public_row(r) for r in listed[:OVERRIDE_DAY_LIMIT]],
         "truncated": max(0, len(listed) - OVERRIDE_DAY_LIMIT)}
    date_from, date_to = _d(plan.get("from")), _d(plan.get("to"))
    days_total = (date_to - date_from).days + 1 if date_from and date_to else len(rows)
    # 组范围没有一份现成的员工列表（只给了组 id），按预览实际返回的日子里出现过的员工算受影响月份，
    # 这对员工范围也成立——预览只会给要改的这些人的日子，用它比调用方传入的 employees 更准
    employee_ids = {r["employeeId"] for r in rows if r.get("employeeId")}
    spans = [(eid, date_from, date_to) for eid in employee_ids] if date_from else []
    # 一天都不变时登记只是钉住排班，数字不会变，不提重算也不列可重算的月份
    changes = s["changedDays"] > 0
    months = affected_months(spans, periods) if changes else AffectedMonths(open=[], closed=[])
    s["months"] = {"open": [vars(m) for m in months.open], "closed": months.closed}
    s["needsRecalculation"] = changes
    header = (f"{s['employees']} 人 × {days_total} 天：{s['changedDays']} 天会变、{s['unchangedDays']} 天不变" +
              (f"、{s['closedDays']} 天已封账不动" if s["closedDays"] else "") +
              (f"；其中 {s['calculatedDays']} 天已有核算结果，改完要重算" if changes else "") +
              (f"；{s['unresolvedDays']} 天没给班次、改不了（考勤组作息这天休息，改成上班要给班次）" if s["unresolvedDays"] else ""))
    lines = [header, *map(_summary_line, s["summary"]), *_text_day_lines(listed, bool(s["summary"]) and s["truncated"] > 0)]
    if changes:
        lines.append(render_months(months))
    return "\n".join(lines), s


# 技术常量：逐条明细的行数上限，超出的进 Excel
OVERRIDE_DAY_LIMIT = 40
# 技术常量：有汇总和 Excel、又没有要留意的行时，文字里举几行做样子
PLAIN_SAMPLE_ROWS = 5


def _text_day_lines(listed: list[dict], summarized: bool) -> list[str]:
    """有按组汇总、全部行又进了 Excel 时，文字只列要留意的行（打了卡、改不了、已封账），其余的人一句「同上」；
    没有要留意的行就举前几行。结构化 rows 不受影响。"""
    if not summarized:
        return override_day_lines(listed)
    attention = [r for r in listed if r.get("punched") or r["unresolved"] or r["closed"]]
    shown = attention or listed[:PLAIN_SAMPLE_ROWS]
    # attention_first 已把要留意的行排在前面，所以其余就是 shown 之后的行
    rest = {r["employeeId"] or r["employeeName"] for r in listed[len(shown):]}
    return override_day_lines(shown) + ([f"其余 {len(rest)} 人同上，见 Excel"] if rest else [])


def _unresolved_now(r: dict) -> str:
    """改不了的天现在排的是什么：后端判改不了看的是考勤组作息，现在的排班可能来自节假日日历，两者可以不一样。"""
    if r["fromKind"] is None:
        return "（现在没有排班）"
    if r["fromShiftName"]:
        return f"（现在排的是 {r['fromShiftName']}）"
    return f"（现在是{label('day_kind', r['fromKind'])}）"


def override_day_lines(rows: list[dict]) -> list[str]:
    """例外排班预览的逐日明细；没给班次改不了的天说清是考勤组作息休息、现在排的是什么，不画一个不会发生的「→」。"""
    lines = []
    for r in rows[:OVERRIDE_DAY_LIMIT]:
        head = f"  {r['date'][5:10]} {who(r['employeeName'], r['weComAccount'])}："
        closed = "，已封账不动" if r["closed"] else ""
        if r["unresolved"]:
            lines.append(f"{head}考勤组作息这天休息，没给班次，改不了{_unresolved_now(r)}{closed}")
            continue
        lines.append(f"{head}{override_side(r['fromKind'], r['fromShiftName'])} → {override_side(r['toKind'], r['toShiftName'])}"
                     + ("，已核算" if r["calculated"] else "") + closed + ("，当天打了卡" if r.get("punched") else ""))
    if len(rows) > OVERRIDE_DAY_LIMIT:
        lines.append(f"还有 {len(rows) - OVERRIDE_DAY_LIMIT} 条")
    return lines


def render_termination(preview: dict, employee: dict, leave_date: str) -> tuple[str, dict]:
    s = {"schedulesRemoved": preview.get("schedulesRemoved", 0), "absentDaysCleared": preview.get("absentDaysCleared", 0), "closedDays": preview.get("closedDays", 0),
         "closedPeriodCodes": preview.get("closedPeriodCodes") or [], "leaveDate": leave_date, "employee": employee}
    closed = ("**注意：" + "、".join(s["closedPeriodCodes"]) + f" 已封账，落在里面的 {s['closedDays']} 天一天都不会变。**\n") if s["closedPeriodCodes"] else ""
    text = (f"{employee['name']} / {employee['account'] or '无账号'} / {'；'.join(employee.get('departments') or []) or '无部门'} / {leave_date}\n"
            f"登记后会抹掉离职日之后的 {s['schedulesRemoved']} 个排班日、清掉 {s['absentDaysCleared']} 天旷工；提交后系统会自动重排、自动重算并刷新月报，不需要再手动重算。\n{closed}"
            "这是 HR 手工登记的值；之后导入的 HR 花名册以花名册为准：那个月这个人一行的离职日期与这里不同，就覆盖这里；花名册上仍在册会恢复在职。")
    return text, s
