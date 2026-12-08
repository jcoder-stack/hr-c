"""批量导入任务（BulkImportTaskDto）翻成人话。纯函数，不打后端；措辞与操作手册 bulk-imports.md 一致。"""

import re

from .labels import label

PERIOD_CODE = re.compile(r"^\d{4}-(0[1-9]|1[0-2])$")
ROSTER = "HR 花名册"
SCHEDULE = "排班"
# 按原因归类后每类举几个行号；技术常量，完整清单在导入报告里
REASON_SAMPLE = 3
# 文件名里的年月：2026.09 / 2026-09 / 2026年9月 / 202609；后面紧跟数字的（20260901 这类日期）不算
_NAME_YEAR_MONTH = re.compile(r"(20\d{2})\s*[.\-_/年]?\s*(1[0-2]|0?[1-9])(?!\d)")
_NAME_MONTH = re.compile(r"(?<!\d)(1[0-2]|0?[1-9])\s*月")
# 归类时把行里的日期、区间抹成占位，同一种原因只算一类
_DATES = re.compile(r"\d{4}-\d{2}-\d{2}(\s*[~～至-]\s*\d{4}-\d{2}-\d{2})?")
# 解析失败行只举前几条，完整清单在任务页与导入报告里；这是对话篇幅的技术限制
ISSUE_SAMPLE = 3
RUNNING = ("排队中", "运行中")


def status(task: dict) -> str:
    return label("bulk_status", task.get("status"))


def _period_pending(p: dict) -> bool:
    return label("run_status", p.get("runStatus")) in RUNNING if p.get("runId") else p.get("skip") is None


def settled(task: dict) -> bool:
    """任务停在一个要等 HR 或已经出结果的状态：待确认、已放弃、已停止，或导入完、勾选的周期也都核算完。"""
    st = status(task)
    if st in ("待确认", "已放弃", "已停止"):
        return True
    return st == "已完成" and not any(_period_pending(p) for p in task.get("periods") or [])


def recalculating(task: dict) -> bool:
    """导入已结束但勾选的周期还在核算：任务状态是「已完成」，数字却还没算完。"""
    return status(task) == "已完成" and not settled(task)


def period_code(month: str | None) -> str | None:
    return month[:7] if month else None


def items(task: dict) -> list[tuple[dict, dict]]:
    pairs = [(f, i) for f in task.get("files") or [] for i in f.get("items") or []]
    return sorted(pairs, key=lambda p: p[1].get("executionOrder") or 0)


def filename_month(name: str) -> tuple[int | None, int] | None:
    """文件名里写的年月（年可缺）；写了多个不同月份或没写时为 None，不猜。"""
    found = {(int(y), int(m)) for y, m in _NAME_YEAR_MONTH.findall(name)}
    if len(found) == 1:
        return next(iter(found))
    if found:
        return None
    months = {int(m) for m in _NAME_MONTH.findall(name)}
    return (None, months.pop()) if len(months) == 1 else None


def month_warnings(task: dict) -> list[str]:
    """花名册文件里没有日期，按任务的所属月份导入；文件名写的月份对不上时提醒。
    只提醒不阻止：文件名不一定可靠，月份由 HR 确认。"""
    month = period_code(task.get("month"))
    if not month:
        return []
    year, mon = int(month[:4]), int(month[5:])
    out = []
    for f, i in items(task):
        if i.get("excluded") or label("import_kind", i.get("kind")) != ROSTER:
            continue
        named = filename_month(f.get("fileName") or "")
        if named is None or (named[1] == mon and named[0] in (None, year)):
            continue
        shown = f"{named[0]}-{named[1]:02d}" if named[0] else f"{named[1]} 月"
        out.append(f"**月份对不上**：花名册「{f.get('fileName')}」文件名写的是 {shown}，所属月份却是 {month}。花名册按所属月份写入在册人员与考勤组，"
                   "导错月会改写那个月的数据，而且不能回滚：开始前请 HR 确认月份，导错了就放弃这次、按正确月份重新要链接。")
    return out


def reason_lines(detail: dict | None, outcomes: tuple[str, ...] = ("失败",)) -> list[str]:
    """导入报告里的行按原因归类：同一种原因只列一次，带行数与前几个行号、账号。"""
    if not detail:
        return []
    groups: dict[tuple[str, str], list[dict]] = {}
    for r in detail.get("rows") or []:
        kind = label("import_row_outcome", r.get("outcome"))
        # 整批提示（行号 0）在 _batch_line 里已列过
        if kind in outcomes and r.get("rowNo"):
            groups.setdefault((kind, _DATES.sub("…", r.get("message") or "")), []).append(r)
    lines = []
    for (kind, reason), rows in sorted(groups.items(), key=lambda g: -len(g[1])):
        sample = "、".join(f"第 {r['rowNo']} 行" + (f"（{r['employeeExternalId']}）" if r.get("employeeExternalId") else "") for r in rows[:REASON_SAMPLE])
        lines.append(f"     {kind} {len(rows)} 行：{reason}（如 {sample}）")
    return lines


def trial_batch_ids(task: dict) -> list[str]:
    """排班表试运行批次：失败行的原因要按批次另取。"""
    return [i["previewBatchId"] for _, i in items(task) if i.get("previewBatchId") and label("import_kind", i.get("kind")) == SCHEDULE and not i.get("excluded")]


def result_batch_ids(task: dict) -> list[str]:
    """正式导入里有失败或逐行提醒的批次。"""
    return [i["batchId"] for _, i in items(task) if i.get("batchId") and (i.get("batch") or {}).get("failed")]


def item_label(file: dict, item: dict) -> str:
    return f"{file.get('fileName')}（{label('import_kind', item.get('kind'))}）"


def blockers(task: dict) -> list[str]:
    return [label("bulk_blocker", b) for b in task.get("blockers") or []]


def site_url(resource_url: str) -> str:
    return resource_url.rstrip("/").removesuffix("/mcp")


def _ticks(task: dict) -> list[str]:
    return list(task.get("recalculatePeriods") or [])


def _batch_line(name: str, b: dict) -> list[str]:
    head = f"{name}：新增 {b.get('created', 0)}、更新 {b.get('updated', 0)}、撤销 {b.get('revoked', 0)}、跳过 {b.get('skipped', 0)}、失败 {b.get('failed', 0)}"
    return [head] + [f"     整批提示：{r['message']}" for r in b.get("rows") or [] if r.get("message")]


def _recognition(file: dict) -> str:
    return f"【{label('file_recognition', file['recognition'])}】" if file.get("recognition") is not None else ""


def render_preview(task: dict, details: dict[str, dict] | None = None) -> str:
    month = period_code(task.get("month"))
    ticks = _ticks(task)
    lines = [f"所属月份 {month or '未填'}；导完重算：{'、'.join(ticks) or '不重算'}。", "将按这个顺序导入："]
    roster_batch, roster_failure, unmapped, mismatch = None, None, [], []
    for f, i in items(task):
        kind = label("import_kind", i.get("kind"))
        if i.get("excluded"):
            lines.append(f"  {i.get('executionOrder')}. {item_label(f, i)}（已移出，不导入）")
            continue
        span = f"{i.get('dataFrom') or '—'}～{i.get('dataTo') or '—'}"
        line = f"  {i.get('executionOrder')}. {item_label(f, i)}：{i.get('totalRows', 0)} 行，数据 {span}"
        if i.get("parseErrorCount"):
            line += f"，解析失败 {i['parseErrorCount']} 行"
        lines.append(line)
        parse_issues = [x for x in i.get("issues") or [] if label("bulk_issue", x.get("kind")) == "解析失败"]
        for x in parse_issues[:ISSUE_SAMPLE]:
            lines.append(f"     第 {x.get('rowNo')} 行（{x.get('account') or '无账号'}）：{x.get('message')}")
        if len(parse_issues) > ISSUE_SAMPLE or (i.get("parseErrorCount") or 0) > len(parse_issues[:ISSUE_SAMPLE]):
            lines.append("     其余解析失败的行在网页的任务页里能看到，正式导入后也会进导入报告")
        unmapped += [x for x in i.get("issues") or [] if label("bulk_issue", x.get("kind")) == "请假类型未映射"]
        if i.get("previewFailure"):
            lines.append(f"     预览失败：{i['previewFailure']}")
        if i.get("warning"):
            lines.append(f"     注意：{i['warning']}")
        if kind == ROSTER:
            roster_batch, roster_failure = i.get("previewBatch"), i.get("rosterPreviewFailure")
        if kind == SCHEDULE:
            lines += _schedule_trial(i, (details or {}).get(i.get("previewBatchId") or ""))
        if kind == "打卡" and month and i.get("dominantMonth") and period_code(i["dominantMonth"]) != month:
            mismatch.append(period_code(i["dominantMonth"]))
    skipped = [f for f in task.get("files") or [] if not f.get("items")]
    if skipped:
        lines.append("不导入的文件：")
        lines += [f"  - {f.get('fileName')}{_recognition(f)}{f.get('message') or ''}" for f in skipped]
    lines += month_warnings(task)
    if roster_failure:
        lines.append(f"花名册试运行失败：{roster_failure}")
    elif roster_batch:
        lines += _batch_line("花名册试运行", roster_batch)
    for code in mismatch:
        lines.append(f"打卡数据集中在 {code}，与所属月份 {month} 不一致：是不是把别的月的文件拖进来了？")
    for x in unmapped:
        lines.append(f"请假类型未映射：{x.get('message')}（{x.get('count', 0)} 行），正式导入时这些行会失败；要先在 HR.C【导入映射】里补上")
    if task.get("estimatedPeriods"):
        lines.append("周期预估：")
        for p in task["estimatedPeriods"]:
            code = p.get("periodCode")
            what = label("bulk_period_skip", p["skip"]) if p.get("skip") is not None else ("会重算" if code in ticks else "未勾选，有本批数据但不重算")
            lines.append(f"  - {code}：{what}")
    bl = blockers(task)
    if bl:
        lines.append("**不能开始**，先解决：" + "；".join(bl))
    lines.append("打卡与审批的导入结果在导入完成后的汇总里查看。")
    return "\n".join(lines)


# 批量导入能认的文件种类；花名册两种任一即可。只用来列清单，不表示每个月都必须有
KIND_CHECKLIST = (("花名册", ("HR 花名册", "企微花名册")), ("打卡", ("打卡",)), ("请假", ("请假",)), ("外出", ("外出",)),
                  ("出差", ("出差",)), ("补卡", ("补卡",)), ("排班表", (SCHEDULE,)))


def preview_struct(task: dict, details: dict[str, dict] | None = None) -> dict:
    """给导入卡片的预览：按条拆开并标级别。error = 挡住开始或正式导入时这些行会失败；warning = 要 HR 留意；info = 说明。
    数字与说法都取自同一份任务数据，和文字版预览一致。"""
    month = period_code(task.get("month"))
    files, trials, notices = [], [], []

    def note(level: str, text: str, file: str | None = None) -> None:
        notices.append({"level": level, "text": text, "file": file})
    for b in blockers(task):
        note("error", f"不能开始：{b}")
    for w in month_warnings(task):
        note("warning", w.replace("**", ""))
    kinds = set()
    for f, i in items(task):
        kind = label("import_kind", i.get("kind"))
        name = f.get("fileName")
        files.append({"file": name, "kind": kind, "rows": i.get("totalRows", 0), "from": i.get("dataFrom"), "to": i.get("dataTo"),
                      "excluded": bool(i.get("excluded")), "parseErrors": i.get("parseErrorCount") or 0})
        if i.get("excluded"):
            continue
        kinds.add(kind)
        if i.get("parseErrorCount"):
            note("error", f"解析失败 {i['parseErrorCount']} 行，这些行不会导入", name)
        if i.get("previewFailure"):
            note("error", f"预览失败：{i['previewFailure']}", name)
        if i.get("warning"):
            note("warning", i["warning"], name)
        for x in i.get("issues") or []:
            if label("bulk_issue", x.get("kind")) == "请假类型未映射":
                note("error", f"请假类型未映射：{x.get('message')}（{x.get('count', 0)} 行），正式导入时这些行会失败；要先在 HR.C【导入映射】里补上", name)
        if kind == "打卡" and month and i.get("dominantMonth") and period_code(i["dominantMonth"]) != month:
            note("warning", f"打卡数据集中在 {period_code(i['dominantMonth'])}，与所属月份 {month} 不一致", name)
        if kind not in (ROSTER, SCHEDULE):
            continue
        failure = i.get("rosterPreviewFailure")
        batch = i.get("previewBatch") or {}
        trials.append({"file": name, "kind": kind, "failure": failure,
                       **{k: batch.get(k, 0) for k in ("created", "updated", "revoked", "skipped", "failed")}})
        if failure:
            note("error" if kind == ROSTER else "warning", f"试运行失败：{failure}" + ("" if kind == ROSTER else "（不阻止导入）"), name)
        for r in batch.get("rows") or []:
            if r.get("message"):
                note("warning", r["message"], name)
        if kind == SCHEDULE and batch.get("failed"):
            reasons = [line.strip() for line in reason_lines((details or {}).get(i.get("previewBatchId") or ""))]
            note("error", f"试运行有 {batch['failed']} 行会失败" + ("：" + "；".join(reasons) if reasons else ""), name)
    for f in task.get("files") or []:
        if not f.get("items"):
            note("warning", f"这个文件不导入{_recognition(f)}{f.get('message') or ''}", f.get("fileName"))
    checklist = [{"kind": k, "found": any(x in kinds for x in xs)} for k, xs in KIND_CHECKLIST]
    order = {"error": 0, "warning": 1, "info": 2}
    notices.sort(key=lambda n: order[n["level"]])
    return {"files": files, "checklist": checklist, "trials": trials, "notices": notices}


def _schedule_trial(item: dict, detail: dict | None) -> list[str]:
    if item.get("rosterPreviewFailure"):
        return [f"     试运行失败：{item['rosterPreviewFailure']}（不阻止导入，正式导入时会再按当时的数据跑）"]
    batch = item.get("previewBatch")
    if not batch:
        return []
    head = _batch_line("     试运行", batch)
    if not batch.get("failed"):
        return head
    return head + reason_lines(detail) + [
        "     试运行按导入前的员工档案：同批花名册里的新人在这里会显示账号未建档，正式导入时先导花名册，这些行可能不再失败；"
        "与已有手工分配重叠的行正式导入时同样会失败，要先在 HR.C【员工分配】处理那些分配，或从文件里去掉这些行"]


def render_execution(task: dict, runs: dict[str, dict], details: dict[str, dict] | None = None) -> str:
    lines = ["任务状态：导入已完成，重算进行中。" if recalculating(task) else f"任务状态：{status(task)}。"]
    if task.get("stopReason"):
        # 后端在已完成的任务上也会写 StopReason（如未自动核算），只有真正停止才说后面的文件没导入
        lines.append(f"已停止：{task['stopReason']}；后面的文件都没有导入。" if status(task) == "已停止" else f"注意：{task['stopReason']}")
    for f, i in items(task):
        outcome = label("bulk_item_outcome", i["outcome"]) if i.get("outcome") is not None else ""
        name = f"  {item_label(f, i)} {outcome}".rstrip()
        if i.get("batch"):
            lines += _batch_line(name, i["batch"])
            lines += reason_lines((details or {}).get(i.get("batchId") or ""))
            lines += [f"     提醒：{r['message']}" for r in (i["batch"].get("rows") or []) if r.get("rowNo") and r.get("message")][:REASON_SAMPLE]
            if i.get("failureMessage"):
                lines.append(f"     原因：{i['failureMessage']}")
        else:
            lines.append(name + (f"：{i['failureMessage']}" if i.get("failureMessage") else ""))
    if task.get("pendingAccountCount"):
        lines.append(f"本次新暂存 {task['pendingAccountCount']} 个账号的 {task.get('pendingRowCount', 0)} 行，等待绑定："
                     "用 hrc_list_unbound_accounts 看是谁，再用 account_bind 绑定；补入后要重算受影响的周期。")
    if task.get("waitTimedOut"):
        lines.append("等待后台作业超时，部分新人的分配可能未计入：过一会儿问 HR 要不要重算受影响的周期，同意后用 hrc_recalculate 在对话里重算。")
    for p in task.get("periods") or []:
        code = p.get("periodCode")
        if p.get("runId"):
            st = label("run_status", p.get("runStatus"))
            run = runs.get(p["runId"]) or {}
            progress = f"（{run.get('succeeded', 0)}/{run.get('totalDays', 0)} 天，失败 {run.get('failed', 0)}）" if run else ""
            lines.append(f"  - {code}：{st}{progress}")
        elif p.get("skip") is not None:
            lines.append(f"  - {code}：{label('bulk_period_skip', p['skip'])}" + ("，问过 HR 后用 hrc_recalculate 在对话里重算" if label("bulk_period_skip", p["skip"]) == "未能发起" else ""))
        else:
            lines.append(f"  - {code}：等待发起")
    return "\n".join(lines)


def summary(task: dict, runs: dict[str, dict] | None = None, details: dict[str, dict] | None = None) -> dict:
    runs = runs or {}

    def progress(p: dict) -> dict | None:
        run = runs.get(p.get("runId")) if p.get("runId") else None
        return {"done": run.get("succeeded", 0), "total": run.get("totalDays", 0), "failed": run.get("failed", 0)} if run else None
    return {
        "settled": settled(task),
        "monthWarnings": month_warnings(task),
        "taskId": task.get("id"), "status": status(task), "month": period_code(task.get("month")), "recalculatePeriods": _ticks(task),
        "blockers": blockers(task),
        "items": [{"file": f.get("fileName"), "kind": label("import_kind", i.get("kind")), "order": i.get("executionOrder"),
                   "excluded": bool(i.get("excluded")), "outcome": label("bulk_item_outcome", i.get("outcome"))} for f, i in items(task)],
        "periods": [{"code": p.get("periodCode"), "runStatus": label("run_status", p.get("runStatus")) if p.get("runId") else None,
                     "skip": label("bulk_period_skip", p["skip"]) if p.get("skip") is not None else None, "progress": progress(p)}
                    for p in task.get("periods") or []],
        "pendingAccounts": task.get("pendingAccountCount", 0),
        **({"preview": preview_struct(task, details)} if status(task) == "待确认" else {}),
    }
