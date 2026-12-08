from datetime import date

from ..labels import label
from ..periods import AffectedMonths, MonthImpact, months_in_range
from ..tools.find_employee import _account
from . import ChangeKind, PreviewResult, register, resolve
from .render import render_months

# 分页上限是技术参数：按账号片段过滤后，完全相等的那条一定在前 100 条里
LOOKUP_LIMIT = 100


def _refused(text: str) -> PreviewResult:
    return PreviewResult(text, {"refused": True}, {}, blocked=True, block_reason="refused")


async def _find_account(api, token, account: str) -> dict:
    page = await api.list_unbound_accounts(token, status=None, filter=account, max_results=LOOKUP_LIMIT)
    for item in page.get("items") or []:
        if item.get("account") == account:
            return item
    raise resolve.ResolveError(f"「{account}」不在待绑定清单里（账号要完全一致，可以先用 hrc_list_unbound_accounts 查）")


def _status(acc: dict) -> str:
    return label("unbound_status", acc.get("status"))


def _kind_label(key) -> str:
    # rowsByKind 的键可能是英文名，也可能是数字字符串
    return label("import_kind", int(key) if isinstance(key, str) and key.isdigit() else key)


def _batch_lines(batches: list[dict]) -> list[str]:
    return [f"{b.get('fileName') or b.get('batchId')}·{_kind_label(b.get('kind'))}·{b.get('rowCount', 0)} 行" for b in batches]


def _date(value) -> str | None:
    return value[:10] if value else None


async def preview_bind(api, token, p, periods):
    account = p["account"]
    acc = await _find_account(api, token, account)
    emp = await resolve.employee(api, token, p["employee"])
    if _status(acc) == "已绑定":
        return _refused(f"账号 {account} 已经绑定给 {acc.get('boundEmployeeName')}。要改绑，先对那个人做 account_unbind。")
    current = _account(emp)
    if current == account:
        return _refused("已经是这个账号，不用再绑。")
    if current:
        return _refused(f"{emp['name']} 已经绑定了企微账号 {current}，一人只能绑一个。确实绑错了就先对此人做 account_unbind。")

    pv = await api.preview_bind_account(token, account, emp["id"])
    date_from, date_to = _date(pv.get("dataFrom")), _date(pv.get("dataTo"))
    months = months_in_range(date.fromisoformat(date_from), date.fromisoformat(date_to) if date_to else None, periods) if date_from else AffectedMonths()
    rows = {_kind_label(k): n for k, n in (pv.get("rowsByKind") or {}).items() if n}
    closed_rows = pv.get("closedRows") or 0

    lines = [f"把企微账号 {account}（企微里的名字：{'、'.join(acc.get('seenNames') or []) or '无'}）绑给 {pv.get('employeeName') or emp['name']}（档案号 {pv.get('archiveNo') or '无'}）。"]
    if rows:
        lines.append("会补入 " + "、".join(f"{k} {n} 行" for k, n in rows.items()) + f"，数据日期 {date_from}～{date_to}。")
        if closed_rows > 0:
            lines.append(f"**其中 {closed_rows} 行落在已封账周期，不会写入。**")
        lines.append(render_months(months))
    else:
        lines.append("没有暂存行要补入，绑定只影响之后的导入。")
    if _status(acc) == "已忽略":
        lines.append("这个账号之前被忽略过，忽略时暂存行已丢弃；要补回那段数据，绑定后需重新导入原文件。")

    needs = bool(rows) and bool(months.open)
    structured = {"account": account, "employee": {"name": pv.get("employeeName") or emp["name"], "archiveNo": pv.get("archiveNo")},
                  "rowsByKind": rows, "dataFrom": date_from, "dataTo": date_to, "closedRows": closed_rows,
                  "months": {"open": [vars(m) for m in months.open], "closed": months.closed}, "needsRecalculation": needs}
    return PreviewResult("\n".join(lines), structured, {"account": account, "employeeId": emp["id"]})


async def execute_bind(api, token, payload):
    return await api.bind_account(token, payload["account"], payload["employeeId"])


async def preview_ignore(api, token, p, periods):
    account = p["account"]
    acc = await _find_account(api, token, account)
    status = _status(acc)
    if status == "已绑定":
        return _refused(f"账号 {account} 已绑定给 {acc.get('boundEmployeeName')}，不能忽略；绑错了先 account_unbind。")
    if status == "已忽略":
        return _refused(f"账号 {account} 已经忽略过了。")
    batches = acc.get("batches") or []
    pending = acc.get("pendingRowCount") or 0
    listing = "".join(f"\n  - {line}" for line in _batch_lines(batches))
    text = (f"忽略企微账号 {account}（企微里的名字：{'、'.join(acc.get('seenNames') or []) or '无'}）：丢弃暂存的 {pending} 行" + (f"：{listing}\n" if listing else "，") +
            "之后导入遇到这个账号直接跳过、不再提示。以后要改主意，可以再用 account_bind 绑定，但丢掉的行要重新导入原文件才能补回。")
    return PreviewResult(text, {"account": account, "pendingRowCount": pending, "batches": batches, "needsRecalculation": False}, {"account": account})


async def execute_ignore(api, token, payload):
    await api.ignore_account(token, payload["account"])
    return {}


async def preview_unbind(api, token, p, periods):
    emp = await resolve.employee(api, token, p["employee"])
    ext = next((e for e in emp.get("externalIds") or [] if e.get("value") == _account(emp)), None) if _account(emp) else None
    if ext is None:
        return _refused(f"{emp['name']} 没有绑定企微账号")
    account = ext["value"]
    source = label("binding_source", ext.get("bindingSource")) if ext.get("bindingSource") is not None else None
    details = [x for x in (source, f"绑定时企微里的名字 {ext['matchedName']}" if ext.get("matchedName") else None, f"{ext['boundAt'][:10]} 绑定" if ext.get("boundAt") else None) if x]
    text = (f"解绑 {emp['name']} 的企微账号 {account}" + (f"（{'，'.join(details)}）" if details else "") +
            f"。解绑后：账号回到待绑定清单，之后的导入不会再按姓名把它自动绑回来；已经导入的打卡和审批仍挂在 {emp['name']} 名下，不会自动挪走。")
    return PreviewResult(text, {"employee": {"name": emp["name"], "account": account}, "bindingSource": source, "needsRecalculation": False}, {"employeeId": emp["id"]})


async def execute_unbind(api, token, payload):
    return await api.unbind_account(token, payload["employeeId"])


register(ChangeKind("account_bind", "Attendance.Employees.BindAccount", preview_bind, execute_bind, "account, employee"))
register(ChangeKind("account_ignore", "Attendance.Employees.BindAccount", preview_ignore, execute_ignore, "account"))
register(ChangeKind("account_unbind", "Attendance.Employees.BindAccount", preview_unbind, execute_unbind, "employee"))


def _names(ids: list[str], batch_names: dict[str, str]) -> str:
    return "、".join(batch_names.get(i, i) for i in ids)


def describe_result(kind_name: str, payload: dict, summary: dict, result: dict, batch_names: dict[str, str]) -> tuple[str, str, str]:
    """apply 之后的结论 / 依据 / 下一步。"""
    if kind_name == "account_ignore":
        return "已忽略", "暂存行已丢弃", "之后导入直接跳过这个账号"
    if kind_name == "account_unbind":
        ids = result.get("affectedBatchIds") or []
        basis = "受影响的导入批次：" + _names(ids, batch_names) if ids else "没有已导入的数据挂在这个人名下"
        nxt = ("如果是绑错了人：在 HR.C 导入页回滚上面这些批次，再重新导入原文件，数据才会按新的绑定落到正确的人身上；回滚与重新导入需要在 HR.C 界面操作。"
               "然后用 account_bind 把账号绑给正确的人；在绑定之前重新导入的，这个账号的行会先暂存，绑定时自动补入。")
        return f"已解绑，账号 {result.get('account') or payload.get('account', '')} 回到待绑定清单", basis, nxt
    created, updated = result.get("created") or 0, result.get("updated") or 0
    conclusion = f"已绑定。补入新增 {created} 行、更新 {updated} 行"
    if result.get("skippedClosed"):
        conclusion += f"；{result['skippedClosed']} 行落在已封账周期没有写入"
    if result.get("skippedOther"):
        conclusion += f"；{result['skippedOther']} 行没有补入（与已有数据重复或行内容有误）"
    ids = result.get("batchIds") or []
    basis = "写回原来的导入批次：" + _names(ids, batch_names) if ids else "没有写回任何导入批次"
    m = summary.get("months") or {}
    if created + updated > 0 and m.get("open"):
        months = AffectedMonths(open=[MonthImpact(**x) for x in m["open"]], closed=list(m.get("closed", [])))
        nxt = "补入的数据还没进核算结果。" + render_months(months) + "\n用 hrc_recalculate 重算这些月份"
    elif created + updated > 0:
        nxt = "补入的行不在未封账月份里，不需要重算"
    else:
        nxt = "没有补入任何行，不需要重算"
    return conclusion, basis, nxt
