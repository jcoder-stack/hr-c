from ..backend import BackendError
from ..bulk import PERIOD_CODE, ROSTER, blockers, item_label, items, month_warnings, period_code, render_preview, status, trial_batch_ids
from ..labels import label
from . import ChangeKind, PreviewResult, register, resolve

PERMISSION = "Attendance.Imports.Create"


def _refused(text: str, basis: str = "", next_step: str = "") -> PreviewResult:
    return PreviewResult(text, {"refused": True}, {}, blocked=True, block_reason="refused", refuse_basis=basis, refuse_next=next_step)


async def _task(api, token, p) -> dict | PreviewResult:
    """不给 task_id 就取本租户未结束的那个任务，与 hrc_bulk_import 一致；找不到时返回拒绝结果。"""
    task_id = str(p.get("task_id") or "").strip()
    if task_id:
        return await api.get_bulk_import(token, task_id)
    task = await api.get_active_bulk_import(token)
    if not task:
        return _refused("现在没有未结束的批量导入任务。", "后端查不到本租户未结束的批量导入。", "要导入先用 hrc_bulk_import（带 month）要上传链接。")
    return task


async def load_details(api, token, ids: list[str]) -> dict[str, dict]:
    """几份导入报告的逐行结果；取不到的那份就不列原因，计数照常给。"""
    out = {}
    for batch_id in ids:
        try:
            out[batch_id] = await api.get_import_batch(token, batch_id)
        except BackendError:
            continue
    return out


def _ticks_text(periods: list[str]) -> str:
    return "、".join(periods) or "不重算"


async def preview_start(api, token, p, periods):
    task = await _task(api, token, p)
    if isinstance(task, PreviewResult):
        return task
    st = status(task)
    if st != "待确认":
        return _refused(f"任务现在是「{st}」，只有待确认的任务能开始。" + ("还在识别，稍后用 hrc_bulk_import 再看。" if st == "预览中" else ""))
    bl = blockers(task)
    if bl:
        return _refused("有阻止项，不能开始：" + "；".join(bl))
    months = month_warnings(task)
    if months:
        # 月份对不上时提交前要 HR 亲口确认月份，不能拿「直接开始」之类的笼统同意代替；整份预览照给，让 HR 看清再答
        text = ("开始后按下面的顺序逐个导入；HR 花名册导入后不能回滚，导入中也不能取消。\n" + render_preview(task, await load_details(api, token, trial_batch_ids(task)))
                + "\n提交前先请 HR 明确回复所属月份对不对；HR 没有明确确认月份，不要提交。")
    else:
        # 内容就是 HR 刚在卡片或分析里看过的那份预览，不再整段重复
        files = "、".join(item_label(f, i) for f, i in items(task) if not i.get("excluded"))
        text = (f"按刚才的预览开始：依次导入 {files}；导完重算 {_ticks_text(task.get('recalculatePeriods') or [])}。"
                "HR 花名册导入后不能回滚，导入中也不能取消。")
    return PreviewResult(text, {"taskId": task["id"], "needsRecalculation": False, "monthToConfirm": bool(months)}, {"taskId": task["id"]})


async def execute_start(api, token, payload):
    return await api.start_bulk_import(token, payload["taskId"])


async def preview_options(api, token, p, periods):
    task = await _task(api, token, p)
    if isinstance(task, PreviewResult):
        return task
    st = status(task)
    if st != "待确认":
        return _refused(f"任务现在是「{st}」，只有待确认时能改所属月份和重算周期。")
    old_month = period_code(task.get("month"))
    new_month = str(p.get("month") or old_month or "").strip() or None
    if new_month and not PERIOD_CODE.match(new_month):
        return _refused("month 要写成 2026-09 这样的年月。")
    current = sorted(task.get("recalculatePeriods") or [])
    if "recalculate_periods" in p:
        if not isinstance(p["recalculate_periods"], list):
            return _refused("recalculate_periods 要给周期编码列表，比如 [\"2026-09\"]；不重算就给空列表 []。")
        new_periods = sorted({str(x).strip() for x in p["recalculate_periods"] or []})
        bad = [x for x in new_periods if not PERIOD_CODE.match(x)]
        if bad:
            return _refused("周期编码要写成 2026-09 这样：" + "、".join(bad))
    elif new_month != old_month and old_month in current:
        # 与前端换月规则一致：旧月份那一期勾着就换成新月份那一期，其余不动
        new_periods = sorted({x for x in current if x != old_month} | {new_month})
    else:
        new_periods = current
    month_changed = new_month != old_month
    if not month_changed and new_periods == current:
        return _refused("和现在一样，不用改。")
    lines = []
    if month_changed:
        lines.append(f"所属月份 {old_month or '未填'} → {new_month}；改了月份，任务会回到预览中重跑花名册试运行，一两分钟后再看预览。")
    lines.append(f"导完重算：{_ticks_text(current)} → {_ticks_text(new_periods)}。")
    if new_periods:
        lines.append("勾选重算周期，提交时还需要『发起重算』权限。")
    estimated = {x.get("periodCode"): x for x in task.get("estimatedPeriods") or []}
    for x in new_periods:
        if estimated and x not in estimated:
            lines.append(f"{x} 不在本批数据范围内，勾了也不起作用。")
        elif x in estimated and label("bulk_period_skip", estimated[x].get("skip")) in ("跳过：已封账", "跳过：尚未开始"):
            lines.append(f"{x} 已封账或尚未开始，勾了也不会重算。")
    return PreviewResult("\n".join(lines), {"taskId": task["id"], "monthChanged": month_changed, "needsRecalculation": False},
                         {"taskId": task["id"], "month": new_month, "periods": new_periods})


async def execute_options(api, token, payload):
    return await api.update_bulk_import_options(token, payload["taskId"], payload["month"], payload["periods"])


async def preview_item(api, token, p, periods):
    task = await _task(api, token, p)
    if isinstance(task, PreviewResult):
        return task
    st = status(task)
    if st != "待确认":
        return _refused(f"任务现在是「{st}」，只有待确认时能移出或恢复文件。")
    if not isinstance(p.get("kind") or "", str):
        return _refused("kind 要写成文字，比如「请假」；一个文件只有一项时可以不写。")
    file, kind, excluded = str(p["file"]).strip(), (p.get("kind") or "").strip(), p["excluded"]
    if not isinstance(excluded, bool):
        return _refused("excluded 要给 true（移出）或 false（恢复）。")
    pairs = [(f, i) for f, i in items(task) if f.get("fileName") == file]
    if not pairs:
        names = "、".join(sorted({f.get("fileName") for f, _ in items(task)}))
        raise resolve.ResolveError(f"本任务里没有叫「{file}」的已识别文件。现有：{names}")
    if kind:
        pairs = [(f, i) for f, i in pairs if label("import_kind", i.get("kind")) == kind]
        if not pairs:
            raise resolve.ResolveError(f"「{file}」里没有「{kind}」这一项。")
    if len(pairs) > 1:
        kinds = "、".join(label("import_kind", i.get("kind")) for _, i in pairs)
        raise resolve.ResolveError(f"「{file}」拆成了多项（{kinds}），说清是哪一种（kind）。")
    f, i = pairs[0]
    if bool(i.get("excluded")) == excluded:
        return _refused(f"{item_label(f, i)} 已经{'移出' if excluded else '在导入清单里'}了。")
    roster = label("import_kind", i.get("kind")) == ROSTER
    text = (f"{'移出' if excluded else '恢复'} {item_label(f, i)}。" + ("移出只影响这一次，文件不删，随时能恢复。" if excluded else "")
            + ("花名册有变动，任务会回到预览中重跑试运行。" if roster else ""))
    return PreviewResult(text, {"taskId": task["id"], "rosterChanged": roster, "needsRecalculation": False},
                         {"taskId": task["id"], "itemId": i["id"], "excluded": excluded})


async def execute_item(api, token, payload):
    return await api.update_bulk_import_item(token, payload["taskId"], payload["itemId"], payload["excluded"])


async def preview_discard(api, token, p, periods):
    task = await _task(api, token, p)
    if isinstance(task, PreviewResult):
        return task
    st = status(task)
    if st in ("预览中", "待确认"):
        text = "放弃后不导入任何数据，暂存的文件删除。"
    elif st in ("等待后台作业", "核算中"):
        text = "导入已经全部结束，放弃只是不再自动发起重算并删除暂存文件；已导入的数据不受影响，没发起的周期要重算时，问过 HR 后用 hrc_recalculate 在对话里重算。"
    else:
        return _refused(f"任务是「{st}」，不能放弃。" + ("导入中不能放弃，等它导完。" if st == "导入中" else ""))
    return PreviewResult(text, {"taskId": task["id"], "needsRecalculation": False}, {"taskId": task["id"]})


async def execute_discard(api, token, payload):
    return await api.discard_bulk_import(token, payload["taskId"])


register(ChangeKind("bulk_import_start", PERMISSION, preview_start, execute_start, "task_id（可选，不写就用未结束的那个任务）", needs_periods=False))
register(ChangeKind("bulk_import_options", PERMISSION, preview_options, execute_options,
                    "task_id（可选，不写就用未结束的那个任务）, month（yyyy-MM，可选）, recalculate_periods（周期编码列表，可选；空列表 = 只导入不重算）", needs_periods=False))
register(ChangeKind("bulk_import_item", PERMISSION, preview_item, execute_item, "task_id（可选，不写就用未结束的那个任务）, file（文件名）, kind（一个文件拆出多项时必填）, excluded（true 移出 / false 恢复）", needs_periods=False))
register(ChangeKind("bulk_import_discard", PERMISSION, preview_discard, execute_discard, "task_id（可选，不写就用未结束的那个任务）", needs_periods=False))
