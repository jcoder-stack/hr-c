"""hrc_reconcile_metrics 的 people 模式：整张企微月报按人整批比对。
逐列比对在 wecom_report，这里只做取数、归类和措辞。"""
from ..auth import unverified_claims
from ..backend import BackendError, HrcApi
from ..labels import label
from ..periods import stale_note
from ..text import four_parts
from ..wecom_report import MAX_PEOPLE_PER_CALL, ColumnResult, ParsedPerson, PersonResult, column_precision, compare_person, num, parse_person
from . import ToolOutcome
from . import explain_metric_gap, reconcile_link
from .explain_metric_gap import _AUTHORITY_PHRASE, _CATEGORY_WORDS, FEEDBACK

# 只在文字里列出的账号数上限；结构化部分是全量
_LIST_LIMIT = 50
# 已知差异分组里文字最多列出的账号数；完整名单在结构化的 knownGroups 里
_GROUP_ACCOUNT_LIMIT = 30
# 需要查的人逐人列明细的上限，其余按列汇总；一次工具结果有客户端大小限制，这是技术常量
_CHECK_DETAIL_LIMIT = 30
# 按列汇总里结构化最多带多少条（账号 + 双方数字）；计数始终是全量
_CHECK_FOLDED_ITEM_LIMIT = 100
# 逐人明细合计的列条数上限：一个人差异列很多时，30 人的明细也会撑爆结果
_CHECK_DETAIL_COLUMN_LIMIT = 90
# 只在一边的人在结构化结果里最多列多少；计数始终是全量
_ONLY_LIST_LIMIT = 100
# 这两种核算方式的人，打卡类列不比对，不需要逐日数据
_NO_PUNCH_MODES = ("人工核算", "全勤推定")


def _error(text: str, outcome: str, **extra) -> ToolOutcome:
    return ToolOutcome(text, {"outcome": outcome, **extra}, is_error=True)


async def _late_early_days(api: HrcApi, token: str, period: str, ids: list[str]) -> dict[str, tuple[int, int]] | None:
    """按人数出迟到 / 早退的天数（同一天多段只算 1 天）；取不到逐日数据时返回 None，由比对标成缺逐日数据。"""
    if not ids:
        return {}
    try:
        rows = await api.day_facts(token, period, employee_ids=ids)
    except BackendError:
        return None
    late: dict[str, set] = {i: set() for i in ids}
    early: dict[str, set] = {i: set() for i in ids}
    for row in rows:
        emp = row.get("employeeId")
        if emp not in late:
            continue
        if (row.get("lateMinutes") or 0) > 0:
            late[emp].add(row.get("date"))
        if (row.get("earlyLeaveMinutes") or 0) > 0:
            early[emp].add(row.get("date"))
    return {i: (len(late[i]), len(early[i])) for i in ids}


def _needs_day_facts(person: ParsedPerson, summary: dict) -> bool:
    if label("settlement_mode", summary.get("settlementMode")) in _NO_PUNCH_MODES:
        return False
    return (("迟到次数" in person.cells and person.cells["迟到次数"].valid and bool(summary.get("lateMinutes")))
            or ("早退次数" in person.cells and person.cells["早退次数"].valid and bool(summary.get("earlyLeaveMinutes"))))


async def _stale_prefix(api: HrcApi, token: str, period: str) -> str:
    """周期过时判定与其他结果工具同一套（原因与建议随原因变）；读不到周期不提示，不拖累对账。"""
    note = await stale_note(api, token, period)
    return f"{note}以下照当前数字比对。" if note else ""


def _known_groups(differing: list[tuple[PersonResult, list[ColumnResult]]]) -> list[dict]:
    """已知差异按条目归并：同一条差异涉及哪些账号，一眼看完。"""
    groups: dict[str, dict] = {}
    for r, bad in differing:
        for c in bad:
            if _classify(c) != "known":
                continue
            first = c.known[0]
            g = groups.setdefault(first["claim"], {"claim": first["claim"], "category": first["category"],
                                                   "authority": first["authority"], "accounts": []})
            if r.account not in g["accounts"]:
                g["accounts"].append(r.account)
    return list(groups.values())


def _classify(column: ColumnResult) -> str:
    if column.status == "unreadable":
        return "unreadable"
    if column.status == "need_day_facts":
        return "need_day_facts"
    return "known" if column.known else "needs_check"


def _column_out(column: ColumnResult) -> dict:
    return {"column": column.key, "unit": column.unit, "theirs": column.theirs_text, "ours": column.ours, "direction": column.direction,
            "class": _classify(column), "known": [{"id": k["id"], "authority": k["authority"], "category": k["category"]} for k in column.known]}


def _column_line(column: ColumnResult) -> str:
    kind = _classify(column)
    if kind in ("unreadable", "need_day_facts"):
        return f"- {column.says}"
    return f"- {column.line}；没有已知条目"


def _gap(column: ColumnResult) -> float:
    if column.theirs is None or column.ours is None:
        return 1.0
    return abs(column.theirs - column.ours) / max(abs(column.theirs), abs(column.ours), 1.0)


def _fold_by_column(rest: list[tuple[PersonResult, list[ColumnResult]]]) -> tuple[dict[str, dict], int]:
    """按列归并；返回（各列汇总，一条明细都没留下的人数）。"""
    folded: dict[str, dict] = {}
    kept = 0
    omitted = 0
    for r, cols in rest:
        listed = False
        for c in cols:
            slot = folded.setdefault(c.key, {"count": 0, "items": []})
            slot["count"] += 1
            if kept < _CHECK_FOLDED_ITEM_LIMIT:
                slot["items"].append({"account": r.account, "theirs": c.theirs_text, "ours": c.ours})
                kept += 1
                listed = True
        omitted += not listed
    return folded, omitted


def _who(account: str, name: str | None, department: str | None) -> dict:
    return {"account": account, "name": name, "department": department}


def _display(item: dict) -> str:
    if item["account"]:
        return item["account"]
    return f"{item.get('name') or '（没姓名）'}（{item.get('department') or '没部门'}，没有企微账号）"


def _account_list(items: list[dict]) -> str:
    shown = "、".join(_display(i) for i in items[:_LIST_LIMIT])
    return shown + (f" 等共 {len(items)} 人" if len(items) > _LIST_LIMIT else "")


async def run_people(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    """分批模式：每批最多 MAX_PEOPLE_PER_CALL 人，只在 HR.C 的人要最后一批带 seen_accounts 才算得出。"""
    period = str(arguments.get("period", "")).strip()
    raw_people = arguments.get("people")
    if not period:
        return _error("period 不能为空：告诉我对哪个月", "bad_input")
    if not isinstance(raw_people, list) or not raw_people:
        return _error("people 不能为空：把月报里每个人整理成一项（account 加各列键）再传", "bad_input")
    if len(raw_people) > MAX_PEOPLE_PER_CALL:
        return _error(f"一次最多 {MAX_PEOPLE_PER_CALL} 人，请分批", "too_many_people", limit=MAX_PEOPLE_PER_CALL)

    people = [parse_person(p) for p in raw_people if isinstance(p, dict)]
    missing = [str(i) for i, p in enumerate(people, start=1) if not p.account]
    if len(people) != len(raw_people) or missing:
        return _error("每个人都要有 account（企微账号）：" + (f"第 {'、'.join(missing)} 项没写" if missing else "有项不是对象"), "bad_input")
    seen = {str(a).strip().casefold() for a in arguments.get("seen_accounts") or []}
    return await compare_people(api, token, period, people, arguments.get("their_source"), bool(arguments.get("last_batch")), seen, whole_sheet=False)


async def run_upload(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    """上传模式：整张表一次比完，只在 HR.C 的人直接算；比对成功后删掉这份上传，失败保留以便重试。"""
    store = reconcile_link.STORE
    upload_id = str(arguments.get("upload") or "").strip()
    stored = store.upload(upload_id) if store is not None and upload_id else None
    if stored is None:
        return _error("没有这份上传（编号不对、已过期，或已经比对过被删掉）：请用 hrc_reconcile_link 重新要一个上传链接，让 HR 重新传一次月报", "upload_missing")
    if str(unverified_claims(token).get("sub")) != stored.user_id:
        return _error("这份上传是另一位 HR 传的，只有传的人自己能比对：请你自己用 hrc_reconcile_link 要链接再传", "upload_forbidden")
    period = str(arguments.get("period") or "").strip()
    if period and period != stored.period:
        return _error(f"这份上传对的是 {stored.period}，和你说的 {period} 不一致：确认周期；要换周期就重新要链接再传", "period_mismatch")
    out = await compare_people(api, token, stored.period, stored.people, arguments.get("their_source") or "上传的企微月报", True, set(), whole_sheet=True)
    # 比对期间 HR 可能重传了新表，只删自己比过的那份
    if not out.is_error and store.upload(upload_id) is stored:
        store.discard(upload_id)
    return out


async def compare_people(api: HrcApi, token: str, period: str, people: list[ParsedPerson], source: str | None,
                         last_batch: bool, seen: set[str], *, whole_sheet: bool) -> ToolOutcome:
    seen_in_batch: set[str] = set()
    duplicated = []
    for p in people:
        key = p.account.casefold()
        if key in seen_in_batch and p.account not in duplicated:
            duplicated.append(p.account)
        seen_in_batch.add(key)
    if duplicated:
        return _error("同一批里账号重复（不分大小写）：" + "、".join(duplicated) + "；每个人只留一项再传"
                      if not whole_sheet else "月报里账号重复（不分大小写）：" + "、".join(duplicated) + "；请 HR 处理表里的重复行后重新传", "bad_input")

    try:
        summaries = await api.list_period_summaries(token, period)
    except BackendError as err:
        return _error(f"没取到 {period} 的汇总：{err.message}", "error")
    if not summaries:
        return _error(f"{period} 还没有汇总数据，没法对账：先汇总这个周期（确认后用 hrc_recalculate 带 summarize_only=true）再比", "no_summaries")
    by_account = {(s.get("weComAccount") or "").casefold(): s for s in summaries if s.get("weComAccount")}

    matched = [(p, by_account[p.account.casefold()]) for p in people if p.account.casefold() in by_account]
    if whole_sheet and not matched:
        return _error(f"表里的账号和 HR.C 的 {period} 一个都对不上，请确认周期和文件", "no_account_matched")
    only_wecom = [_who(p.account, p.name, p.department) for p in people if p.account.casefold() not in by_account]

    ids = list(dict.fromkeys(s["employeeId"] for p, s in matched if _needs_day_facts(p, s)))
    days = await _late_early_days(api, token, period, ids)
    precision = column_precision(people)
    kb = explain_metric_gap.KNOWLEDGE

    results: list[PersonResult] = []
    for person, summary in matched:
        counted = None if days is None else days.get(summary.get("employeeId"))
        late, early = counted if counted else (None, None)
        results.append(compare_person(person, summary, late, early, kb, precision))

    batch_accounts = {p.account.casefold() for p in people}
    only_hrc = ([_who(s.get("weComAccount") or None, s.get("employeeName"), s.get("departmentName")) for s in summaries
                 if not s.get("weComAccount") or s["weComAccount"].casefold() not in batch_accounts | seen] if last_batch else [])

    agree_people = differ_people = excluded_people = 0
    differing: list[tuple[PersonResult, list[ColumnResult]]] = []
    excluded: list[PersonResult] = []
    col_agree = col_differ = col_not_compared = known_items = check_items = nothing_compared = 0
    presumed: list[PersonResult] = []
    per_column: dict[str, dict] = {}
    for r in results:
        for c in r.columns:
            slot = per_column.setdefault(c.key, {"unit": c.unit, "agree": 0, "differ": 0, "notCompared": 0, "theirsTotal": 0.0, "oursTotal": 0.0})
            if c.status == "not_compared_settlement":
                slot["notCompared"] += 1
                continue
            slot["agree" if c.status == "agree" else "differ"] += 1
            if c.theirs is not None and c.ours is not None:
                slot["theirsTotal"] += c.theirs
                slot["oursTotal"] += c.ours
        if r.settlement_mode == "全勤推定":
            presumed.append(r)
        bad = [c for c in r.columns if c.status in ("differ", "unreadable", "need_day_facts")]
        col_agree += sum(1 for c in r.columns if c.status == "agree")
        col_not_compared += sum(1 for c in r.columns if c.status == "not_compared_settlement")
        col_differ += len(bad)
        known_items += sum(1 for c in bad if _classify(c) == "known")
        check_items += sum(1 for c in bad if _classify(c) != "known")
        if r.fully_excluded:
            excluded_people += 1
            excluded.append(r)
        elif bad:
            differ_people += 1
            differing.append((r, bad))
        elif any(c.status == "agree" for c in r.columns):
            agree_people += 1
        else:
            nothing_compared += 1

    header_not_compared: dict[str, int] = {}
    unknown: dict[str, int] = {}
    for r in results:
        for k in r.not_compared_columns:
            header_not_compared[k] = header_not_compared.get(k, 0) + 1
        for k in r.unknown_columns:
            unknown[k] = unknown.get(k, 0) + 1
    # 没匹配上的人的不比列、认不出的列也要计，否则这类列在「只在企微」的人身上被悄悄吞掉
    for p in people:
        if p.account.casefold() in by_account:
            continue
        for k in p.not_compared:
            header_not_compared[k] = header_not_compared.get(k, 0) + 1
        for k in p.unknown:
            unknown[k] = unknown.get(k, 0) + 1

    n = len(people)
    stale = await _stale_prefix(api, token, period)
    conclusion = (f"{period} 全员对账（{"全表" if whole_sheet else "本批"} {n} 人）：一致 {agree_people} 人；有差异 {differ_people} 人"
                  f"（可能是已知差异 {known_items} 项、需要查 {check_items} 项）；不比对（核算方式）{excluded_people} 人；"
                  f"只在企微 {len(only_wecom)} 人、只在 HR.C {len(only_hrc)} 人")
    if nothing_compared:
        conclusion += f"；没有可比列 {nothing_compared} 人"
    if stale:
        conclusion = f"{stale}\n{conclusion}"

    known_groups = _known_groups(differing)
    to_check = [(r, [c for c in bad if _classify(c) != "known"]) for r, bad in differing]
    to_check = [(r, cols) for r, cols in to_check if cols]
    to_check.sort(key=lambda item: (-max(_gap(c) for c in item[1]), -len(item[1]), item[0].account.casefold()))
    cut, columns_shown = 0, 0
    while cut < min(len(to_check), _CHECK_DETAIL_LIMIT) and (cut == 0 or columns_shown + len(to_check[cut][1]) <= _CHECK_DETAIL_COLUMN_LIMIT):
        columns_shown += len(to_check[cut][1])
        cut += 1
    shown, rest = to_check[:cut], to_check[cut:]
    folded, omitted = _fold_by_column(rest)
    if rest:
        conclusion += f"\n需要查的共 {len(to_check)} 人，下面按差距从大到小列出前 {len(shown)} 人（差距最大的在前）的明细，其余按列汇总；没列出的人修正口径或补充已知差异后再比一次就会出现"
    basis: list[str] = []
    if known_groups:
        basis.append("可能是已知差异（按差异归并，不逐人列数；按差异方向匹配，不是定论；要看某个人的明细用 hrc_reconcile_metrics 的单个数字写法）：")
        basis.extend(f"- {g['claim']}（{_CATEGORY_WORDS[g['category']]}；{_AUTHORITY_PHRASE[g['authority']]}）：{len(g['accounts'])} 人 — {'、'.join(g['accounts'][:_GROUP_ACCOUNT_LIMIT])}"
                     + (f" 等 {len(g['accounts'])} 人" if len(g["accounts"]) > _GROUP_ACCOUNT_LIMIT else "") for g in known_groups)
    if to_check:
        basis.append("需要查的人（按人）：")
        for r, bad in shown:
            basis.append(f"{r.account}：")
            basis.extend(_column_line(c) for c in bad)
    if folded:
        basis.append(f"其余 {len(rest)} 人按列汇总（账号后可用 hrc_reconcile_metrics 的单个数字写法看明细）：")
        for key, v in folded.items():
            accounts = [i["account"] for i in v["items"]]
            basis.append(f"- {key}：{v['count']} 人 — {'、'.join(accounts[:_GROUP_ACCOUNT_LIMIT])}"
                         + (f" 等 {v['count']} 人" if v["count"] > _GROUP_ACCOUNT_LIMIT else ""))
        if omitted:
            basis.append(f"其中 {omitted} 人没有列出明细；修正口径或补充已知差异后重传再比")
    if agree_people:
        basis.append(f"一致的 {agree_people} 人不逐个列出。")
    if excluded:
        basis.append("不比对（核算方式）的人：")
        basis.append(f"- 人工核算，所有数字不比对，以 HR 人工核算表为准：{_account_list([_who(r.account, r.name, r.department) for r in excluded])}")
    if presumed:
        basis.append(f"全勤推定的人比非打卡列（含应出勤天数），打卡类列没比（{len(presumed)} 人）：{_account_list([_who(r.account, r.name, r.department) for r in presumed])}")
    if nothing_compared:
        basis.append(f"{nothing_compared} 人没有可比的列（传来的列都是不比对或认不出的）。")
    if per_column:
        basis.append("已比对的人合计（各列：一致 / 不一致 / 不比对 人数；企微合计 / 我们合计）：")
        basis.extend(f"- {k}：{v['agree']} / {v['differ']} / {v['notCompared']}；{num(v['theirsTotal'])} / {num(v['oursTotal'])} {v['unit']}"
                     for k, v in per_column.items())
    if only_wecom:
        basis.append(f"只在企微（HR.C 的 {period} 汇总里找不到这个账号）：{_account_list(only_wecom)}")
    if only_hrc:
        basis.append(f"只在 HR.C（企微月报里没有）：{_account_list(only_hrc)}")
    if not last_batch:
        basis.append("只在 HR.C 的人要看完所有批次才知道，这一批没查；最后一批带 last_batch: true 和 seen_accounts 再查。")
    capped = [name for name, items in (("只在企微", only_wecom), ("只在 HR.C", only_hrc)) if len(items) > _ONLY_LIST_LIMIT]
    if capped:
        basis.append(f"{'、'.join(capped)}的名单结构化结果里只带前 {_ONLY_LIST_LIMIT} 人，总人数见上面的结论。")
    if header_not_compared:
        basis.append("不比对的列（口径依赖企微自己的判定，或 HR.C 没有这个概念）：" + "、".join(f"{k}（{v} 人）" for k, v in header_not_compared.items()))
    if unknown:
        basis.append("对不上的列（整列没比，不猜）：" + "、".join(f"{k}（{v} 人）" for k, v in unknown.items()))

    steps = []
    if check_items:
        steps.append(f"需要查的 {check_items} 项先挑差距最大的几项用 hrc_reconcile_metrics 的单个数字写法深挖（带账号、周期、指标和企微值），查完问 HR 要不要接着查下一批；没有对应指标的列用 hrc_get_employee_period 看这个人的月汇总")
    if known_items:
        steps.append("已知差异是按差异方向匹配的可能原因，不是定论，要确认同样用 hrc_reconcile_metrics 的单个数字写法")
    if only_wecom:
        steps.append("只在企微的人先查账号有没有关联员工、这个周期有没有排班")
    if not last_batch:
        steps.append("还有后续批次就接着传，最后一批带 last_batch: true 和此前各批的 seen_accounts")
    next_step = ("；".join(steps) + "。" if steps else "没有需要处理的差异。") + " " + FEEDBACK

    structured = {
        "outcome": "ok", "mode": "people", "period": period, "lastBatch": last_batch,
        "counts": {"people": n, "agree": agree_people, "differ": differ_people, "notCompared": excluded_people,
                   "onlyInWeCom": len(only_wecom), "onlyInHrc": len(only_hrc), "needsCheckPeople": len(to_check), "needsCheckShown": len(shown), "needsCheckOmitted": omitted, "nothingCompared": nothing_compared, "knownItems": known_items, "needsCheckItems": check_items},
        "columnCounts": {"agree": col_agree, "differ": col_differ, "notCompared": col_not_compared,
                         "total": col_agree + col_differ + col_not_compared},
        "knownGroups": known_groups,
        "people": [{**_who(r.account, r.name, r.department), "settlementMode": r.settlement_mode, "columns": [_column_out(c) for c in bad]}
                   for r, bad in shown],
        "needsCheckByColumn": folded,
        "columns": {k: {**v, "theirsTotal": round(v["theirsTotal"], 2), "oursTotal": round(v["oursTotal"], 2)} for k, v in per_column.items()},
        "onlyInWeCom": only_wecom[:_ONLY_LIST_LIMIT], "onlyInHrc": only_hrc[:_ONLY_LIST_LIMIT],
        "notComparedColumns": header_not_compared, "unknownColumns": unknown,
        "stale": bool(stale),
    }
    echo = f"你给我的是：{period} 的 {n} 人企微月报（{source or '来源未说明'}）"
    return ToolOutcome(four_parts(echo, conclusion, "\n".join(basis) or "没有需要列出的内容。", next_step), structured)
