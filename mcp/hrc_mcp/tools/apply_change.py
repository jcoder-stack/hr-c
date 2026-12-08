import httpx

from ..backend import BackendError, HrcApi
from ..changes import REGISTRY, kind_permissions
from ..changes import accounts, assignments, bulk_imports, bulk_makeup, config, corrections, group_hours, request_policies, rules, settings, tags, termination, versions  # noqa: F401
from ..labels import label
from ..periods import AffectedMonths, MonthImpact
from ..changes.render import render_months
from ..preview_store import PreviewStore
from ..text import four_parts
from . import ToolOutcome, ToolSpec

STORE = PreviewStore()
MUST_PREVIEW = "这个改动必须先预览。请调用 hrc_preview_change，把影响讲给 HR，确认后再提交。"

DESCRIPTION = ("提交一个已经预览过的改动。提交前必须先把预览的影响原样讲给 HR，等 HR 明确同意再提交，不要替 HR 同意；同一轮讲完几条预览后，HR 一次明确同意可以覆盖这几条。必须带 hrc_preview_change 返回的 preview_token；令牌一次性、10 分钟有效，没有它一律拒绝。"
               "提交不会自动重算；要不要重算、什么时候重算由 HR 决定（重算用 hrc_recalculate 选月份；删除某一版规则时系统自动重算；批量导入开始除外：它导完自动重算勾选的周期，用 hrc_bulk_import 看进度）。不要用它做没预览过的事，也不能删除任何东西。")
INPUT_SCHEMA = {"type": "object", "properties": {"preview_token": {"type": "string"}}, "required": ["preview_token"]}
OUTPUT_SCHEMA = {"type": "object", "properties": {"changeKind": {"type": "string"}, "applied": {"type": "boolean"}, "months": {"type": "object"}, "outcome": {"type": "string"}, "result": {"type": "object"}}}


def _months(summary: dict) -> AffectedMonths:
    m = summary.get("months") or {}
    return AffectedMonths(open=[MonthImpact(**x) for x in m.get("open", [])], closed=list(m.get("closed", [])))


def _batch_label(batch: dict) -> str:
    # 同名文件会分多次导入，光有文件名分不出该回滚哪一个批次
    extra = [x for x in (label("import_kind", batch["kind"]) if batch.get("kind") is not None else None,
                         f"{batch['creationTime'][:10]} 导入" if batch.get("creationTime") else None) if x]
    return (batch.get("fileName") or batch["id"]) + (f"（{'，'.join(extra)}）" if extra else "")


async def _account_outcome(api: HrcApi, token: str, entry, result: dict) -> ToolOutcome:
    ids = list((result or {}).get("batchIds") or []) + list((result or {}).get("affectedBatchIds") or [])
    names: dict[str, str] = {}
    if ids:
        try:
            names = {b["id"]: _batch_label(b) for b in await api.list_import_batches(token, 1000)}
        except BackendError:
            pass  # 没有导入权限就退回显示批次 id
    conclusion, basis, nxt = accounts.describe_result(entry.kind, entry.payload, entry.summary, result or {}, names)
    shown = {**(result or {}), "batchNames": [names.get(i, i) for i in ids]}
    return ToolOutcome(four_parts(entry.kind, conclusion, basis, nxt), {"changeKind": entry.kind, "applied": True, "outcome": "applied", "result": shown})


def _status_table(kind: str) -> str | None:
    """后端回的 status 是枚举整数，只有知道含义的才写进人话；不认识的不写，免得 HR 看到一个裸数字。"""
    if kind.startswith("correction_"):
        return "correction_status"
    return {"termination": "employee_status"}.get(kind) or ("bulk_status" if kind.startswith("bulk_import_") else None)


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    entry = STORE.take(str(arguments.get("preview_token") or ""))
    if entry is None:
        return ToolOutcome(MUST_PREVIEW, {"applied": False, "outcome": "must_preview"}, is_error=True)
    kind = REGISTRY[entry.kind]
    try:
        result = await kind.execute(api, token, entry.payload)
    except BackendError as err:
        return ToolOutcome(four_parts(entry.kind, f"没有改成：{err.message}", "后端拒绝了提交，什么都没变。", "令牌已作废；调整后重新预览再提交。"), {"changeKind": entry.kind, "applied": False, "outcome": "rejected"}, is_error=True)
    except (httpx.TimeoutException, httpx.TransportError):
        return ToolOutcome(four_parts(entry.kind, "**不确定是否已提交**：请求超时或连接中断。", "后端可能已经执行，也可能没有。", ("先用 hrc_list_unbound_accounts（状态选全部，账号填进 filter）或 hrc_find_employee 核对绑定现状，再决定要不要重新预览提交；令牌已作废。" if entry.kind.startswith("account_")
                                                                                 else "先用 hrc_bulk_import 看任务现在的状态，再决定要不要重新预览提交；令牌已作废。" if entry.kind.startswith("bulk_import_")
                                                                                 else "先用 hrc_describe_config 核对现状，再决定要不要重新预览提交；令牌已作废。")),
                           {"changeKind": entry.kind, "applied": False, "outcome": "uncertain"}, is_error=True)
    if entry.kind.startswith("bulk_import_"):
        st = label("bulk_status", (result or {}).get("status"))
        if entry.kind == "bulk_import_start":
            nxt = "导入在后台进行：接着带 wait_seconds=50 调 hrc_bulk_import 等结果，没结束可以再调，同一任务累计最多等 5 分钟；等满还没结束就告诉 HR 还在跑，HR 问时再查。"
        elif entry.kind == "bulk_import_discard":
            nxt = "已放弃。要重新导入就用 hrc_bulk_import（带 month）要新链接。"
        elif entry.summary.get("monthChanged") or entry.summary.get("rosterChanged"):
            nxt = "花名册要重新试运行，一两分钟后用 hrc_bulk_import 看新的预览。"
        else:
            nxt = "用 hrc_bulk_import 看更新后的预览。"
        return ToolOutcome(four_parts(entry.kind, "已提交。", f"任务现在是「{st}」。", nxt),
                           {"changeKind": entry.kind, "applied": True, "outcome": "applied", "result": {"taskId": entry.payload.get("taskId"), "status": st}})
    if entry.kind.startswith("account_"):
        return await _account_outcome(api, token, entry, result)
    months = _months(entry.summary)
    # 纠正类改动后端自动重算（D207），离职登记也自动重排重算，各自有专门的说法；
    # 其余改动如果预览时已确认影响面为空，就不该再暗示「数字还是旧的」
    if entry.kind == "termination":
        nxt = "系统已自动重排、重算并刷新月报；" + (f"{'、'.join(months.closed)} 已封账，一天没变。" if months.closed else "") + " 这是 HR 手工登记的值；之后导入的 HR 花名册以花名册为准：那个月这个人一行的离职日期与这里不同，就覆盖这里；花名册上仍在册会恢复在职。"
    elif entry.kind == "correction_revoke" and entry.summary.get("reviewOnly"):
        nxt = "已撤销确认，这天回到未复核；数字不变，不需要重算。"
    elif entry.kind == "correction_confirm_revoke":
        nxt = (f"已撤销 {(result or {}).get('revokedCount', 0)} 天的确认，这几天回到未复核；其余数字不变，不需要重算。"
               "班次与打卡不符的天例外：确认排班一并撤回，系统已自动重算，这些天回到待处理，不计出勤、工时、请假。")
    elif entry.kind == "correction_confirm":
        nxt = f"已确认 {(result or {}).get('confirmedCount', 0)} 天，待复核里不再出现；以后判定变了会自动失效。"
    elif entry.kind == "bulk_makeup":
        r = result or {}
        nxt = (f"已补 {r.get('cards', 0)} 张卡（{r.get('people', 0)} 人 {r.get('days', 0)} 天），系统按人排上重算（补卡最早一天的前一天到最晚一天的后一天），"
               "几十秒到几分钟；用 hrc_get_employee_period 核对。补错了用 correction_revoke 逐条作废。")
    elif entry.kind.startswith("correction_"):
        submitted_fields = entry.payload.get("fields") or {}
        date_from = (result or {}).get("dateFrom") or submitted_fields.get("DateFrom")
        date_to = (result or {}).get("dateTo") or submitted_fields.get("DateTo")
        nxt = f"系统已自动重算 {date_from} 至 {date_to} 并刷新月报（需要几十秒）；用 hrc_get_employee_period 核对。"
    elif entry.summary.get("afterApply"):
        nxt = entry.summary["afterApply"]
    elif entry.summary.get("needsRecalculation") is False and not entry.kind.startswith("correction_"):
        nxt = "已提交，不涉及已核算的结果，不需要重算。"
    elif not months.open and not months.closed:
        nxt = "没有落在任何周期里的改动，不需要重算。"
    elif not months.open:
        nxt = "改动只落在已封账月份，一天都不会变；不需要重算。已封账：" + "、".join(months.closed)
    else:
        nxt = "数字还是旧的。" + render_months(months) + "\n要不要重算、什么时候重算由 HR 决定（重算用 hrc_recalculate 指定月份）。"
    keys = {k: v for k, v in (result or {}).items() if k in ("name", "tagName", "priority", "effectiveDate", "expiryDate", "leaveDate", "status", "detail", "dateFrom", "dateTo", "confirmedCount", "revokedCount", "cards", "people", "days")} if isinstance(result, dict) else {"count": len(result.get("items", [])) if isinstance(result, dict) else None}
    # 后端有的字段这次没填（如新建规则的 tagName），回显 None 只会让人以为没关联上
    shown = {k: v for k, v in keys.items() if k != "status" and v is not None}
    if "status" in keys and (table := _status_table(entry.kind)):
        shown["status"] = label(table, keys["status"])
    return ToolOutcome(four_parts(entry.kind, "已提交。", "后端返回：" + (", ".join(f"{k}={v}" for k, v in shown.items()) or "成功"), nxt),
                       {"changeKind": entry.kind, "applied": True, "months": {"open": [vars(m) for m in months.open], "closed": months.closed}, "outcome": "applied", "result": keys})


SPEC = ToolSpec(name="hrc_apply_change", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA, permission="Attendance.Assignments", handler=run, any_of=kind_permissions())
