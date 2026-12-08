import asyncio
from dataclasses import dataclass, field

from ..backend import BackendError, HrcApi
from ..changes.resolve import ResolveError
from ..changes.resolve import employee as resolve_employee
from ..metrics import METRICS, fmt, parse_metric
from ..text import four_parts
from . import ToolOutcome, ToolSpec
from . import explain_metric_gap
from .explain_metric_gap import _CATEGORY_WORDS, FEEDBACK, PRESUMED_DAYS_NOTE, RowError, compare_row, unit_problem
from .find_employee import _account
from .reconcile_people import run_people, run_upload
from ..wecom_report import COLUMNS, MAX_PEOPLE_PER_CALL, NOT_COMPARED

# 技术上限：一张企微月报表整理成一次调用的规模；超过就分批，不截断
MAX_ROWS = 300
MAX_CONCURRENT_EMPLOYEES = 4

DESCRIPTION = (
    "HR 把企微月报里关心的几个人、几列数字贴进对话时用：由你把表整理成 rows（每行 employee、metric、their_value、可选 their_unit）一次传入，"
    "工具对每行查我们的值、比对差异、对照已知差异清单，按「一致 / 已知差异可解释 / 没有已知条目 / 对不上人或指标」汇总，每人只取一次数据。"
    "次数和分钟是两个指标：HR 说「迟到 N 次」用 迟到次数，说「迟到 N 分钟」用 迟到；早退同理（早退次数 / 早退）。"
    "只有一个数字（谁、哪个月、哪个指标、多少）时不用 rows，直接填 employee、period、metric、their_value（可选 their_unit、their_source），"
    "工具会按后端口径把算式拆开、对照已知差异清单下结论，没有已知条目会明说；单天问题 metric 填「当天结果」并带 date。"
    "rows 只接月度指标。"
    "人工核算的人所有数字、全勤推定的人打卡类数字不比对，单列为「不比对（核算方式）」，人工核算的以 HR 人工核算表为准。"
    "一次最多 300 行，超过请分批；企微数字必须来自 HR 给的内容，不要自己补。"
    "HR 要拿整张企微月报（很多人、很多列）全员对账时，首选：先用 hrc_reconcile_link 给 HR 上传链接，HR 传好并按页面写的人数与列确认后，"
    "一次调用只填 period 和 upload（uploadId）；整张表一次比完，不分批、不用 last_batch 和 seen_accounts，只在 HR.C 的人直接给出，比对成功后上传即删，失败不删可重试；"
    "输出与 people 一致（汇总、已知差异、需要查、深挖、推测、反馈照常）。只有浏览器上传用不了时才用后备的 people：不用 rows，每人一项，account 是企微账号，其余键是月报表头去掉括号单位的原文"
    "（值照月报原样，保留小数位，空格或 -- 照传）。会比对的列：" + "、".join(c.key for c in COLUMNS) + "；"
    "不比对的列（传了只计数）：" + "、".join(sorted(NOT_COMPARED)) + "、各种加班列、每天一列的逐日状态列（如「1 星期二」）；"
    "姓名、部门、所属规则、职务、工号只是身份信息，不比对也不算认不出，逐日状态列和这些身份列都可以不传；其余列工具会报告为认不出，整列不比；"
    "每次最多 100 人，更多分批，每批同一个 period，最后一批带 last_batch: true，并把此前各批的全部账号放进 seen_accounts，工具才能找出只在 HR.C 的人。"
    "people 按每列的显示精度比对，人工核算的人整行不比、全勤推定的人比非打卡列（含应出勤天数）、打卡类列没比；休息天数、加班等不比的列和认不出的列单列说明。"
    "people 的结果里已知差异按条目归并（条目、人数、账号），不逐人列数；只有没有已知条目的差异才逐人列出；要看某个人某一列的明细用 hrc_reconcile_metrics 的单个数字写法。"
    "单个数字、rows、people、upload 只用一种；只问一个人的一两个数字时用单个数字写法或 rows，不要拿整张表模式查个别人。"
    "不要用它看某天为什么这么判（hrc_explain_day）或某月的完整结果（hrc_get_employee_period）。"
)

INPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "period": {"type": "string", "description": "周期编码，如 2026-08"},
        "employee": {"type": "string", "description": "单个数字写法：姓名或企微账号"},
        "metric": {"type": "string", "description": "单个数字写法：指标键或中文名，如 实际出勤 / ActualAttendanceDays；迟到 / 早退按分钟比，迟到次数 / 早退次数按次数比；单天问题填「当天结果」"},
        "their_value": {"type": ["number", "string"], "description": "单个数字写法：对方给的数字；metric 是「当天结果」时为文字"},
        "their_unit": {"type": "string", "enum": ["分钟", "小时", "天", "次"], "description": "单个数字写法：对方数字的单位，不传按指标本位单位"},
        "date": {"type": "string", "description": "单个数字写法：YYYY-MM-DD，metric 是「当天结果」时必填"},
        "rows": {
            "type": "array",
            "description": "企微数字，每行一个人的一个指标；同一个人的多个指标分多行写",
            "items": {
                "type": "object",
                "properties": {
                    "employee": {"type": "string", "description": "姓名或企微账号，账号最准"},
                    "metric": {"type": "string", "description": "指标键或中文名，如 实际出勤 / 迟到 / 请假时长；迟到 / 早退按分钟比，迟到次数 / 早退次数按次数比"},
                    "their_value": {"type": ["number", "string"], "description": "企微给的数字"},
                    "their_unit": {"type": "string", "enum": ["分钟", "小时", "天", "次"], "description": "不传按指标本位单位"},
                },
                "required": ["employee", "metric", "their_value"],
            },
        },
        "people": {
            "type": "array",
            "description": f"后备：浏览器上传用不了时，把整张企微月报分批贴进来，每人一项（最多 {MAX_PEOPLE_PER_CALL} 人），与 rows、upload 三选一",
            "items": {
                "type": "object",
                "properties": {"account": {"type": "string", "description": "企微账号"}},
                "required": ["account"],
                "additionalProperties": True,
            },
        },
        "upload": {"type": "string", "description": "hrc_reconcile_link 返回的 uploadId；HR 在页面上传好月报后填它，整张表一次比完，与 rows、people 三选一"},
        "last_batch": {"type": "boolean", "description": "people 模式：这是最后一批；只有最后一批才给出只在 HR.C 的人"},
        "seen_accounts": {"type": "array", "items": {"type": "string"}, "description": "people 模式：此前各批的全部账号"},
        "their_source": {"type": "string", "description": "数字的来源，如「企微月报」"},
    },
    "required": ["period"],
}

OUTPUT_SCHEMA = {
    "type": "object",
    "properties": {
        "outcome": {"type": "string"},
        "period": {"type": "string"},
        "counts": {"type": "object", "properties": {"needsCheckPeople": {"type": "integer"}, "needsCheckShown": {"type": "integer"}, "needsCheckOmitted": {"type": "integer"}}},
        "rows": {"type": "array", "items": {"type": "object"}},
        "mode": {"type": "string"},
        "lastBatch": {"type": "boolean"},
        "stale": {"type": "boolean"},
        "columnCounts": {"type": "object"},
        "columns": {"type": "object", "additionalProperties": {"type": "object", "properties": {
            "unit": {"type": "string"}, "agree": {"type": "integer"}, "differ": {"type": "integer"}, "notCompared": {"type": "integer"},
            "theirsTotal": {"type": "number"}, "oursTotal": {"type": "number"}}}},
        "people": {"type": "array", "items": {"type": "object"}},
        "needsCheckByColumn": {"type": "object", "additionalProperties": {"type": "object", "properties": {
            "count": {"type": "integer"}, "items": {"type": "array", "items": {"type": "object", "properties": {
                "account": {"type": ["string", "null"]}, "theirs": {"type": "string"}, "ours": {"type": ["number", "null"]}}}}}}},
        "onlyInWeCom": {"type": "array", "items": {"type": "object"}},
        "onlyInHrc": {"type": "array", "items": {"type": "object"}},
        "notComparedColumns": {"type": "object"},
        "unknownColumns": {"type": "object"},
        "knownGroups": {"type": "array", "items": {"type": "object", "properties": {
            "claim": {"type": "string"}, "category": {"type": "string"}, "authority": {"type": "string"},
            "accounts": {"type": "array", "items": {"type": "string"}}}}},
        "limit": {"type": "integer"},
        **{k: v for k, v in explain_metric_gap.OUTPUT_SCHEMA["properties"].items() if k not in ("outcome", "period")},
    },
}

_NO_ENTRY = "没有已知条目"


@dataclass
class _Row:
    index: int
    employee: str
    metric_text: str
    raw_value: object
    unit: str | None
    period: str = ""
    metric_key: str | None = None
    emp: dict | None = None
    reason: str | None = None
    status: str | None = None
    compared: dict | None = None
    not_in_period: bool = False
    groups: dict = field(default_factory=dict)

    @property
    def label(self) -> str:
        return f"第 {self.index} 行 {self.employee or '（没写人）'} / {self.metric_text or '（没写指标）'}"


def _parse(row: _Row) -> None:
    """只做不用联网的校验；失败的行直接记为对不上，不进入取数。"""
    assert explain_metric_gap.KNOWLEDGE is not None
    key = parse_metric(row.metric_text, explain_metric_gap.KNOWLEDGE.metric_names)
    if key is None:
        names = "、".join(zh for k, zh in explain_metric_gap.KNOWLEDGE.metric_names.items() if k in METRICS and k != "DayStatus")
        row.reason = f"没有「{row.metric_text}」这个指标，可选：{names}"
    elif key == "DayStatus":
        row.reason = "当天结果请用 hrc_explain_day"
    elif not row.employee:
        row.reason = "没写是谁"
    elif (problem := unit_problem(METRICS[key], row.unit or METRICS[key].unit)):
        row.reason = problem
    else:
        try:
            float(row.raw_value)
        except (TypeError, ValueError):
            row.reason = f"「{row.raw_value}」不是数字"
    if row.reason:
        row.status = "unmatched"
    else:
        row.metric_key = key


def _compare(row: _Row, view: dict, source: str | None) -> None:
    assert row.emp is not None and row.metric_key is not None
    try:
        compared = compare_row(view, row.emp, row.period, row.metric_key, row.raw_value, row.unit, None, source)
    except RowError as err:
        row.status, row.reason = "unmatched", err.message
        return
    row.compared = compared
    if compared.get("not_comparable"):
        row.status, row.reason = "not_comparable", compared["says"]
        return
    row.groups = compared["groups"]
    if compared["diff"] == 0:
        row.status = "agree"
    elif compared["matches"]["explains"]:
        row.status = "explained"
    else:
        row.status = "unexplained"


def _line(row: _Row) -> str:
    c = row.compared
    metric = METRICS[row.metric_key]
    verb = "高" if c["diff"] > 0 else "低"
    line = (f"{c['metric']['name']}：企微 {fmt(c['theirs']['normalized'], metric.unit)}，我们 {fmt(c['ours'], metric.unit)}，"
            f"我们比企微{verb} {fmt(abs(c['diff']), metric.unit)}")
    explains = row.groups["explains"]
    if explains:
        first = explains[0]
        return f"- {line}；可能是已知差异（{_CATEGORY_WORDS[first['category']]}）：{c['matches']['explains'][0]}"
    return f"- {line}；{_NO_ENTRY}"


def _diff_section(rows: list[_Row]) -> list[str]:
    by_person: dict[str, list[_Row]] = {}
    for r in rows:
        by_person.setdefault(_account(r.emp) or r.employee, []).append(r)
    lines = ["有差异的行（按人）："]
    for person, person_rows in by_person.items():
        lines.append(f"{person}：")
        lines.extend(_line(r) for r in person_rows)
    return lines


def _explained_section(rows: list[_Row]) -> list[str]:
    counts: dict[tuple[str, str], int] = {}
    for r in rows:
        first = r.groups["explains"][0]
        key = (first["category"], r.compared["matches"]["explains"][0])
        counts[key] = counts.get(key, 0) + 1
    lines = ["可解释的差异按已知条目归类（按差异方向匹配，是可能原因，不是定论；要确认用 hrc_reconcile_metrics 的单个数字写法看算式）："]
    lines.extend(f"- {_CATEGORY_WORDS[category]}：{claim}（{n} 行）" for (category, claim), n in counts.items())
    return lines


def _not_comparable_section(rows: list[_Row]) -> list[str]:
    return ["不比对（核算方式）的行：", *(f"- {r.label}：{r.reason}" for r in rows)]


def _presumed_days_section(rows: list[_Row]) -> list[str]:
    return [f"- {r.label}：{PRESUMED_DAYS_NOTE.format(n=r.compared['presumedDays'])}" for r in rows]


def _next_step(counts: dict[str, int], not_in_period: bool, manual_rows: int = 0) -> str:
    parts = []
    if counts["not_comparable"]:
        parts.append(f"不比对的 {counts['not_comparable']} 行不用再查差异" + ("（人工核算的以 HR 人工核算表为准）" if manual_rows else ""))
    if counts["unexplained"]:
        parts.append(f"没有已知条目的 {counts['unexplained']} 行，逐条用 hrc_reconcile_metrics 的单个数字写法深挖（带上人、周期、指标和企微值）")
    if counts["explained"]:
        parts.append("可解释的行要看完整算式或处理办法，同样用 hrc_reconcile_metrics 的单个数字写法")
    if counts["unmatched"]:
        parts.append("对不上的行补清人（账号最准）或指标后再传"
                     + ("；该周期没有这个人的排班，要先查此人是否在这个周期、有没有排班" if not_in_period else ""))
    if counts["missing"]:
        parts.append("没取到的行稍后重试")
    return ("；".join(parts) + "。" if parts else "没有需要处理的差异。") + " " + FEEDBACK


async def _resolve_all(api: HrcApi, token: str, rows: list[_Row], gate: asyncio.Semaphore) -> None:
    async def one(query: str) -> dict | str:
        async with gate:
            try:
                return await resolve_employee(api, token, query)
            except ResolveError as err:
                return str(err)
            except BackendError as err:
                return f"没取到：查人失败（{err.message}）"

    queries = list(dict.fromkeys(r.employee for r in rows if r.status is None))
    results = dict(zip(queries, await asyncio.gather(*(one(q) for q in queries))))
    for r in rows:
        if r.status is not None:
            continue
        found = results[r.employee]
        if isinstance(found, dict):
            r.emp = found
        elif found.startswith("没取到："):
            r.status, r.reason = "missing", found.removeprefix("没取到：")
        else:
            r.status, r.reason = "unmatched", found


@dataclass
class _NotInPeriod:
    """周期视图 404：这个人在该周期里没有排班或周期不存在，是对不上而不是没取到，重试没用。"""
    reason: str


async def _fetch_views(api: HrcApi, token: str, period: str, rows: list[_Row], gate: asyncio.Semaphore) -> dict[str, dict | str | _NotInPeriod]:
    async def one(emp_id: str) -> dict | str | _NotInPeriod:
        async with gate:
            try:
                return await api.get_employee_period(token, period, emp_id)
            except BackendError as err:
                if err.status == 404:
                    return _NotInPeriod(f"{period} 里没有这个人的排班或周期不存在")
                return err.message

    ids = list(dict.fromkeys(r.emp["id"] for r in rows if r.emp is not None and r.status is None))
    return dict(zip(ids, await asyncio.gather(*(one(i) for i in ids))))


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    if explain_metric_gap.KNOWLEDGE is None:
        return ToolOutcome("知识库未装载", {"outcome": "no_knowledge"}, is_error=True)

    single = arguments.get("metric") is not None or arguments.get("their_value") is not None
    given = [k for k in ("rows", "people", "upload") if arguments.get(k) is not None]
    if single and not given:
        # 只有一个数字：按后端口径拆算式、对照已知差异下结论
        return await explain_metric_gap.run(api, token, arguments)
    if single:
        return ToolOutcome("单个数字（employee、metric、their_value）与 rows、people、upload 只用一种", {"outcome": "bad_input"}, is_error=True)
    if len(given) > 1:
        return ToolOutcome("rows、people、upload 只能给一个：整张月报先用 hrc_reconcile_link 让 HR 上传再填 upload，个别数字用 rows", {"outcome": "bad_input"}, is_error=True)
    if not given:
        return ToolOutcome("要给一种写法：一个数字填 employee、metric、their_value；几个数字用 rows；整张月报先用 hrc_reconcile_link 让 HR 上传再填 upload", {"outcome": "bad_input"}, is_error=True)
    if given[0] == "upload":
        return await run_upload(api, token, arguments)
    if given[0] == "people":
        return await run_people(api, token, arguments)

    period = str(arguments.get("period", "")).strip()
    source = arguments.get("their_source")
    raw_rows = arguments.get("rows") or []
    if not raw_rows:
        return ToolOutcome("rows 不能为空：把要对的几行（人、指标、企微数字）整理好再传", {"outcome": "bad_input"}, is_error=True)
    if len(raw_rows) > MAX_ROWS:
        return ToolOutcome(f"一次最多 {MAX_ROWS} 行，请分批", {"outcome": "too_many_rows", "limit": MAX_ROWS}, is_error=True)

    rows = [_Row(i, str(r.get("employee") or "").strip(), str(r.get("metric") or "").strip(), r.get("their_value"), r.get("their_unit"))
            for i, r in enumerate(raw_rows, start=1)]
    for r in rows:
        r.period = period
        _parse(r)

    gate = asyncio.Semaphore(MAX_CONCURRENT_EMPLOYEES)
    await _resolve_all(api, token, rows, gate)
    views = await _fetch_views(api, token, period, rows, gate)

    for r in rows:
        if r.status is not None:
            continue
        view = views[r.emp["id"]]
        if isinstance(view, _NotInPeriod):
            r.status, r.reason, r.not_in_period = "unmatched", view.reason, True
        elif isinstance(view, str):
            r.status, r.reason = "missing", view
        else:
            _compare(r, view, source)

    fetched = [r for r in rows if r.emp is not None or r.status == "missing"]
    if fetched and all(r.status == "missing" for r in fetched):
        reasons = "；".join(dict.fromkeys(r.reason for r in fetched))
        return ToolOutcome(f"没取到任何一行的数据：{reasons}", {"outcome": "error"}, is_error=True)

    by_status = {s: [r for r in rows if r.status == s] for s in ("agree", "explained", "unexplained", "unmatched", "missing", "not_comparable")}
    counts = {s: len(v) for s, v in by_status.items()}
    judged = len(rows) - counts["missing"]
    mode_counts = {mode: sum(1 for r in by_status["not_comparable"] if r.compared["settlementMode"] == mode) for mode in ("人工核算", "全勤推定")}

    echo = f"你给我的是：{period} 的 {len(rows)} 行企微数字（{source or '来源未说明'}）"
    scope = f"共 {judged} 行" + (f"（不含没取到的 {counts['missing']} 行）" if counts["missing"] else "")
    conclusion = (f"{scope}：一致 {counts['agree']} 行；有差异、已知差异可解释 {counts['explained']} 行；"
                  f"有差异、没有已知条目 {counts['unexplained']} 行；对不上人或指标 {counts['unmatched']} 行")
    if counts["not_comparable"]:
        detail = "、".join(f"{mode} {n}" for mode, n in mode_counts.items() if n)
        conclusion += f"；不比对 {counts['not_comparable']} 行（{detail}）"

    basis: list[str] = []
    differing = by_status["explained"] + by_status["unexplained"]
    if differing:
        basis.extend(_diff_section(sorted(differing, key=lambda r: r.index)))
    if by_status["explained"]:
        basis.extend(_explained_section(by_status["explained"]))
    if by_status["agree"]:
        basis.append(f"一致的 {counts['agree']} 行不逐条列出。")
    if by_status["not_comparable"]:
        basis.extend(_not_comparable_section(sorted(by_status["not_comparable"], key=lambda r: r.index)))
    noted = [r for r in rows if r.compared is not None and r.compared.get("presumedDays")]
    if noted:
        basis.append("夹有全勤推定天的行：")
        basis.extend(_presumed_days_section(noted))
    if by_status["unmatched"]:
        basis.append("对不上的行：")
        basis.extend(f"- {r.label}：{r.reason}" for r in by_status["unmatched"])
    if by_status["missing"]:
        basis.append("没取到的行：")
        basis.extend(f"- {r.label}：{r.reason}" for r in by_status["missing"])

    structured = {
        "outcome": "ok",
        "period": period,
        "counts": counts,
        "rows": [_row_structured(r) for r in rows],
    }
    return ToolOutcome(four_parts(echo, conclusion, "\n".join(basis), _next_step(counts, any(r.not_in_period for r in rows), mode_counts["人工核算"])), structured)


def _row_structured(r: _Row) -> dict:
    base = {"index": r.index, "employee": r.employee, "metric": r.metric_text, "status": r.status, "reason": r.reason}
    if r.compared is None:
        return base
    c = r.compared
    if c.get("not_comparable"):
        return {**base, "account": c["employee"]["account"], "settlementMode": c["settlementMode"]}
    return {**base, "account": c["employee"]["account"], "ours": c["ours"], "theirs": c["theirs"], "diff": c["diff"],
            "direction": c["direction"], "matches": c["matches"]}


SPEC = ToolSpec(
    name="hrc_reconcile_metrics",
    description=DESCRIPTION,
    input_schema=INPUT_SCHEMA,
    output_schema=OUTPUT_SCHEMA,
    permission="Attendance.Periods",
    handler=run,
)
