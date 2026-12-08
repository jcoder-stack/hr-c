import asyncio
from datetime import date

import httpx

from ..backend import BackendError, Forbidden, HrcApi, Unauthorized
from ..changes import resolve
from ..changes.resolve import ResolveError
from ..periods import completeness_text, data_completeness, import_hints, parse_periods
from ..text import four_parts
from . import ToolOutcome, ToolSpec
from .evidence_common import attempt, employment_spans, who
from .find_employee import _account

# 技术常量：一次最多比几个周期、结构化数据与文字各列几个人、每页取几行；不是业务口径
_MAX_PERIODS = 12
_ROW_LIMIT = 50
_TEXT_ROWS = 10
_PAGE = 200
_TYPES = (("absentDays", "旷工"), ("lateDays", "迟到"), ("earlyLeaveDays", "早退"), ("missingCheckInDays", "缺上班卡"), ("missingCheckOutDays", "缺下班卡"), ("shiftMismatchDays", "班次与打卡不符"))
_NEXT = ("这是取证数据，不是结论；据此区分长期问题与偶发时，每条都要标推测并附依据与核实办法。"
         "转述给 HR 时不念条目编号、不给置信度百分比。对照哪些候选原因用 hrc_list_anomaly_causes；深挖某人某个周期用 hrc_get_employee_evidence。"
         "数据齐备度有提示时，先告诉 HR 哪类数据没导全或数字可能过时，再分析其余异常。")

DESCRIPTION = (
    "取证类：连续几个周期里每人各周期的异常天数与各类型天数，按有异常的周期数、再按总天数从多到少排，供区分长期问题（每期都有、类型相同）与偶发。"
    "每期标出这个人那期在不在职（不在职的期没有数据，不算没有异常）。可按部门 / 考勤组缩小，或只看一个人。"
    "只给数字与排序，不给原因；数据供分析，结论须标推测并附依据与核实办法。HR 问「谁老是有异常」「近 3 个月谁一直迟到」「这个人是不是每个月都这样」时用它；"
    "看几个周期由 HR 说，HR 没说就先问，不要自己定。"
    "不要用它看单个周期谁有异常（用 hrc_list_period_issues），也不要用它分析某个周期的异常分布（用 hrc_get_anomaly_landscape）。"
)
INPUT_SCHEMA = {"type": "object", "properties": {
    "period": {"type": "string", "description": "最后一个周期的编码，如 2026-09"},
    "count": {"type": "integer", "minimum": 2, "maximum": _MAX_PERIODS, "description": "连同 period 往前一共看几个周期，由 HR 说，没说先问"},
    "department": {"type": "string", "description": "部门名或完整路径，含下级"},
    "group": {"type": "string", "description": "考勤组名"},
    "employee": {"type": "string", "description": "只看这个人：姓名或企微账号"}},
    "required": ["period", "count"]}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "periods": {"type": "array", "items": {"type": "string"}, "description": "实际比的周期，从早到晚"},
    "people": {"type": ["array", "null"], "items": {"type": "object"},
               "description": "一人一行：account（企微账号，没有时为 null）、name（姓名，取不到为 null）、department、group（最后一个有异常的周期的组）、"
                              "periodsWithIssues、totalIssueDays、byPeriod（周期编码 → issueDays、unreviewedDays、byType 各类型天数，一天可命中多种；"
                              "那期没有异常为 issueDays 0；那期不在职为 null；任职记录没取到时没有异常的期也写 issueDays 0）；"
                              "只列至少一期有异常的人，按 periodsWithIssues、再按 totalIssueDays 从多到少，不设门槛"},
    "periodCompleteness": {"type": "object", "additionalProperties": {"type": "object", "properties": {
        "stale": {"type": ["boolean", "null"]}, "inProgress": {"type": ["boolean", "null"]}, "importHints": {"type": ["array", "null"], "items": {"type": "string"}}}},
        "description": "周期编码 → 那期的数据齐备度：stale（数字可能已过时，与 hrc_get_period_status 同义，已封账为 false）、importHints（有提示的导入种类，如「请假没导过」「打卡 3 行因账号未关联员工被跳过」；"
                       "周期进行中时没覆盖到周期末不算提示，周期还没开始时为空）、inProgress（已开始未结束）；那期周期视图没取到时都为 null"},
    "unavailable": {"type": "object", "description": "没取到的周期（或 employment 任职记录）及原因"},
    "truncated": {"type": "integer", "description": "超出行数上限没列的人数"}}}


async def _all_summaries(api: HrcApi, token: str, period, dept_id: str | None, group_id: str | None) -> list[dict]:
    """一个周期全部异常人，按页取完；totalCount 可能在翻页间变化，空页也终止。"""
    items: list[dict] = []
    while True:
        params = dict(from_=period.date_from.isoformat(), to=period.date_to.isoformat(), department_id=dept_id, group_id=group_id, max_results=_PAGE)
        body = await api.list_issue_summaries(token, **params, skip=len(items))
        page = body.get("items") or []
        items.extend(page)
        if not page or len(items) >= (body.get("totalCount") or 0):
            return items


def _who(row: dict) -> str:
    return who(row["name"], row["account"])


def _stale(code: str, completeness: dict) -> str:
    return "（数字可能已过时）" if (completeness.get(code) or {}).get("stale") else ""


def _single_conclusion(cells: dict[str, dict | None], completeness: dict, short: str) -> str:
    """只看一个人时不说「几人」：逐期列天数、不在职与数字可能已过时；只有每期都在职、都没过时、都是 0 天才一句说没有异常。"""
    employed = [c for c in cells.values() if c is not None]
    if len(employed) == len(cells) and not any(_stale(code, completeness) for code in cells) and not any(c["issueDays"] for c in employed):
        return f"这 {len(cells)} 期都没有异常{short}。"
    listed = "；".join(f"{code} 不在职" if c is None else (f"{code} {c['issueDays']} 天" if c["issueDays"] else f"{code} 没有异常") + _stale(code, completeness)
                      for code, c in cells.items())
    issues = sum(1 for c in employed if c["issueDays"])
    if not employed:
        head = f"这 {len(cells)} 期都不在职"
    elif not issues:
        head = f"在职的 {len(employed)} 期都没有异常"
    else:
        head = f"{len(employed)} 期里 {issues} 期有异常"
    return f"{head}{short}：{listed}。"


def _period_text(code: str, cell: dict | None, completeness: dict) -> str:
    if cell is None:
        return f"{code} 不在职"
    types = "、".join(f"{zh} {n}" for zh, n in cell["byType"].items() if n)
    # 导入提示是整期的事，在文末每期写一次；逐人只标数字可能已过时
    return f"{code} {cell['issueDays']} 天" + (f"（{types}）" if types else "") + _stale(code, completeness)


async def run(api: HrcApi, token: str, arguments: dict, today: date | None = None) -> ToolOutcome:
    code = str(arguments.get("period", "")).strip()
    count = arguments.get("count")
    if isinstance(count, bool) or not isinstance(count, int) or not 2 <= count <= _MAX_PERIODS:
        return ToolOutcome(f"count 要给 2 到 {_MAX_PERIODS} 之间的周期个数；看几个周期请 HR 说。", {"periods": []}, is_error=True)
    try:
        periods = parse_periods(await api.list_periods(token))
        dept = await resolve.department(api, token, arguments["department"]) if str(arguments.get("department") or "").strip() else None
        grp = await resolve.group(api, token, arguments["group"]) if str(arguments.get("group") or "").strip() else None
        emp = await resolve.employee(api, token, arguments["employee"]) if str(arguments.get("employee") or "").strip() else None
    except Unauthorized:
        raise
    except ResolveError as err:
        return ToolOutcome(str(err), {"periods": []}, is_error=True)
    except Forbidden:
        return ToolOutcome("没有查看周期、部门、考勤组或员工的权限，请找管理员开通。", {"periods": []}, is_error=True)
    except BackendError as err:
        return ToolOutcome(f"周期列表没读到：{err.message}", {"periods": []}, is_error=True)
    except httpx.HTTPError:
        return ToolOutcome("暂时连不上后端，没能读到周期列表，稍后再试。", {"periods": []}, is_error=True)
    end = next((i for i, p in enumerate(periods) if p.code == code), None)
    if end is None:
        return ToolOutcome(f"没有找到周期 {code}，请确认周期编码（如 2026-09）。", {"periods": []}, is_error=True)
    picked = periods[max(0, end - count + 1):end + 1]
    dept_id, group_id = (dept or {}).get("id"), (grp or {}).get("id")

    results = await asyncio.gather(*(attempt(_all_summaries(api, token, p, dept_id, group_id), "异常") for p in picked),
                                   *(attempt(api.get_period(token, p.code), "周期") for p in picked),
                                   attempt(api.all_employees(token), "员工"))
    (employees, employees_err), per_period, views = results[-1], results[:len(picked)], results[len(picked):-1]
    # 齐备度只是附注：某期周期视图没取到只影响那一期，不算那期的异常没取到
    dcs = {p.code: (None if wb is None else data_completeness(wb, today), err) for p, (wb, err) in zip(picked, views)}
    completeness = {c: {"stale": None, "inProgress": None, "importHints": None} if dc is None else {"stale": dc["stale"], "inProgress": dc["inProgress"], "importHints": import_hints(dc)} for c, (dc, _) in dcs.items()}
    unavailable = {p.code: err for p, (_, err) in zip(picked, per_period) if err}
    if employees_err:
        unavailable["employment"] = employees_err
    fetched = [(p, rows) for p, (rows, _) in zip(picked, per_period) if rows is not None]
    codes = [p.code for p in picked]
    if not fetched:
        reasons = "；".join(f"{k}：{v}" for k, v in unavailable.items())
        return ToolOutcome(f"{codes[0]} 至 {codes[-1]} 的异常没取到：{reasons}。稍后再试。", {"periods": codes, "people": None, "unavailable": unavailable}, is_error=True)

    by_emp: dict[str, dict] = {}
    for p, rows in fetched:
        for r in rows:
            eid = r.get("employeeId")
            if emp is not None and eid != emp["id"]:
                continue
            account = r.get("weComAccount") or None
            row = by_emp.setdefault(eid, {"account": account, "name": r.get("employeeName") or None, "byPeriod": {}})
            row.update(department=r.get("departmentName"), group=r.get("attendanceGroupName"))
            row["byPeriod"][p.code] = {"issueDays": r.get("issueDays") or 0, "unreviewedDays": r.get("unreviewedDays") or 0,
                                       "byType": {zh: r.get(k) or 0 for k, zh in _TYPES}}
    by_id = {e["id"]: e for e in employees or []}

    def filled(eid: str, by_period: dict) -> dict:
        """没有异常的期补成 0 天，那期不在职补成 None；按周期顺序排。"""
        out = dict(by_period)
        for p, _ in fetched:
            if p.code in out:
                continue
            spans = employment_spans(by_id.get(eid), p.date_from.isoformat(), p.date_to.isoformat()) if employees is not None else None
            # 任职记录没取到或名单里没有这个人时，不能说此人那期不在职
            out[p.code] = None if spans == [] else {"issueDays": 0, "unreviewedDays": 0, "byType": {zh: 0 for _, zh in _TYPES}}
        return {c: out[c] for c in codes if c in out}
    people = []
    for eid, row in by_emp.items():
        row["byPeriod"] = filled(eid, row["byPeriod"])
        cells = [c for c in row["byPeriod"].values() if c]
        people.append({**row, "periodsWithIssues": sum(1 for c in cells if c["issueDays"]), "totalIssueDays": sum(c["issueDays"] for c in cells)})
    people.sort(key=lambda r: (-r["periodsWithIssues"], -r["totalIssueDays"], _who(r)))

    dept_group = (f"部门「{dept['path']}」（含下级）" if dept else "") + (f"考勤组「{grp.get('name')}」" if grp else "")
    short = f"（只有 {len(codes)} 个周期，比要的 {count} 个少）" if len(codes) < count else ""
    done = len(fetched)
    missing = f"{'、'.join(k for k in unavailable if k != 'employment')}没取到。" if len(unavailable) - ("employment" in unavailable) else ""
    if emp is not None:
        echo = f"{codes[0]} 至 {codes[-1]} 共 {len(codes)} 个周期，{dept_group}{who(emp.get('name'), _account(emp))}各周期的异常天数"
        # 名单里没有这个人时用解析到的员工本身判断在不在职
        by_id.setdefault(emp["id"], emp)
        conclusion = _single_conclusion(people[0]["byPeriod"] if people else filled(emp["id"], {}), completeness, short) + missing
    else:
        echo = f"{codes[0]} 至 {codes[-1]} 共 {len(codes)} 个周期{dept_group}每人各周期的异常天数"
        every = sum(1 for r in people if r["periodsWithIssues"] == done)
        conclusion = (f"至少一期有异常 {len(people)} 人{short}；取到的 {done} 个周期每个周期都有异常的 {every} 人，只有一期有的 {sum(1 for r in people if r['periodsWithIssues'] == 1)} 人。" + missing)
    def row_text(r: dict) -> str:
        return (f"{_who(r)} · {r['department']} · {r['group'] or '无考勤组'} · {r['periodsWithIssues']} 期有异常，共 {r['totalIssueDays']} 天："
                + "；".join(_period_text(c, v, completeness) for c, v in r["byPeriod"].items()))
    basis = ["每期的天数取自该周期的异常汇总；一天可命中多种类型；只排序不筛。"]
    if emp is not None:
        # 只看一个人时结论已逐期列过，这里只补各类型天数
        basis += [row_text(r) for r in people]
    else:
        basis.append(f"前 {min(_TEXT_ROWS, len(people))} 人：" if people else "没有人有异常。")
        basis += [f"  - {row_text(r)}" for r in people[:_TEXT_ROWS]]
    basis += [f"{c} 的{completeness_text(dc)}" + (f"：{err}" if err else "") for c, (dc, err) in dcs.items() if completeness_text(dc)]
    basis += [f"{k} 没取到：{v}" if k != "employment" else f"任职记录没取到：{v}；没有异常的周期不知道在不在职，按 0 天列" for k, v in unavailable.items()]
    structured = {"periods": codes, "people": people[:_ROW_LIMIT], "periodCompleteness": completeness, "unavailable": unavailable, "truncated": max(0, len(people) - _ROW_LIMIT)}
    return ToolOutcome(four_parts(echo, conclusion, "\n".join(basis), _NEXT), structured)


SPEC = ToolSpec(name="hrc_get_anomaly_history", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Calculation", handler=run)
