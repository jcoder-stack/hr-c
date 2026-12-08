from datetime import date, datetime

import httpx

from ..backend import BackendError, HrcApi
from ..days import TENANT_TZ
from ..labels import label
from ..periods import (NOT_SUMMARIZED, PUNCH_NOT_IMPORTED, PUNCH_PARTIAL_PREFIX, _period_ended, _period_started, import_coverage, local_time, parse_periods, punch_progress_note,
                       stale_action, stale_reasons)
from ..text import CONFIRM_HINT, four_parts
from . import ToolOutcome, ToolSpec

DESCRIPTION = (
    "看周期（月份）的状态：封没封账、汇总到哪一步、覆盖多少人、数字是不是已经过时（改过配置或导入过数据但还没重算），以及每种导入的数据齐备度：覆盖区间、没导过、没覆盖整个周期、因账号未关联跳过的行数——HR 问「这个月数据导全了吗」时用它。"
    "不传月份给全部周期的一览，传了给该月详情。"
    "不要用它看某个人的考勤结果（用 hrc_get_employee_period）或异常清单（用 hrc_list_period_issues）；"
    "它只回答「这个月现在处于什么状态、能不能信月报、能不能封账」——HR 问「这个月能不能封账」时用它。"
)
INPUT_SCHEMA = {"type": "object", "properties": {"period": {"type": "string", "description": "周期编码，如 2026-08；不传则列出全部"}}}
OUTPUT_SCHEMA = {"type": "object", "properties": {
    "periods": {"type": "array", "items": {"type": "object"}}, "code": {"type": "string"}, "closed": {"type": "boolean"},
    "stale": {"type": "boolean"}, "staleReasons": {"type": "array", "items": {"type": "string"}},
    "setupIssues": {"type": "object"}, "importCoverage": {"type": "array", "items": {"type": "object"}}, "lastRun": {"type": ["object", "null"]},
    "closeReadiness": {"type": ["object", "null"]}, "closeCheck": {"enum": ["not_ended", "unavailable", "checked", "closed"]}}}


async def _close_readiness(api: HrcApi, token: str, code: str, wb: dict, closed: bool, today: date | None) -> tuple[str, dict | None]:
    """封账检查只是补充信息：没权限或接口失败时不影响状态本身，但要说明没查到。返回 (closeCheck, readiness)。"""
    if closed:
        return "closed", None
    if not _period_ended(wb, today):
        return "not_ended", None
    try:
        raw = await api.get_close_readiness(token, code)
    except (BackendError, httpx.HTTPError):
        return "unavailable", None
    return "checked", {"canClose": bool(raw.get("canClose")), "blockers": [label("close_blocker", b.get("kind")) for b in raw.get("blockers") or []],
            "unreviewedEmployees": raw.get("unreviewedEmployees") or 0,
            "shiftMismatchPendingEmployees": raw.get("shiftMismatchPendingEmployees") or 0,
            "shiftMismatchPendingDays": raw.get("shiftMismatchPendingDays") or 0}


async def run(api: HrcApi, token: str, arguments: dict, today: date | None = None) -> ToolOutcome:
    code = (arguments.get("period") or "").strip()
    try:
        if not code:
            periods = parse_periods(await api.list_periods(token))
            rows = [{"code": p.code, "status": label("period_status", 1 if p.closed else 0), "summarizedAt": p.summarized_at.isoformat() if p.summarized_at else None,
                     "summarizedEmployees": p.summarized_employees} for p in periods]
            now_date = today or datetime.now(TENANT_TZ).date()
            for r, p in zip(rows, periods):
                r["started"] = p.date_from <= now_date
            listing = "\n".join(f"  - {r['code']}  {r['status']}  " + ("还没开始" if not r["started"] else f"汇总 {r['summarizedEmployees']} 人  "
                                 + (('汇总于 ' + local_time(r['summarizedAt'])) if r['summarizedAt'] else '尚未汇总')) for r in rows)
            return ToolOutcome(four_parts("你要看全部周期的状态", f"共 {len(rows)} 个周期：\n{listing}",
                                          "封账的月份数字不再变化；未封账的以最后一次汇总为准。", "要看某个月是否过时、有哪些配置问题，告诉我月份。"),
                               {"periods": rows})
        wb = await api.get_period(token, code)
    except BackendError as err:
        return ToolOutcome(f"查询没有完成：{err.message}（周期 {code or '列表'}）", {"code": code}, is_error=True)

    closed = wb.get("status") in (1, "Closed")
    reasons = stale_reasons(wb, today)
    started = _period_started(wb, today)
    # 后端每次回齐全部配置问题键，没问题的是 0；只留非零项才不会把「没有」当成「有」
    setup = {label("setup_issue", k if not str(k).isdigit() else int(k)): v for k, v in (wb.get("setupIssues") or {}).items() if v}
    last_run = None if not wb.get("lastRunId") else {"id": wb["lastRunId"], "status": label("run_status", wb.get("lastRunStatus")),
                                                       "succeeded": wb.get("lastRunSucceeded"), "failed": wb.get("lastRunFailed"), "totalDays": wb.get("lastRunTotalDays")}
    coverage = import_coverage(wb)
    close_check, readiness = await _close_readiness(api, token, code, wb, closed, today)
    structured = {"code": code, "closed": closed, "stale": bool(reasons) and not closed, "staleReasons": reasons, "setupIssues": setup, "lastRun": last_run,
                  "summarizedAt": wb.get("summarizedAtUtc"), "summarizedEmployees": wb.get("summarizedEmployees"), "issueDays": wb.get("issueDays"), "issueEmployees": wb.get("issueEmployees"),
                  "importCoverage": coverage, "closeReadiness": readiness, "closeCheck": close_check, "started": started}
    if closed:
        conclusion = f"{code} 已封账，数字不再变化。"
    elif reasons:
        conclusion = f"{code} 未封账，**数字可能已过时**：" + "；".join(reasons) + "。"
    elif not started:
        conclusion = f"{code} 这个周期还没开始，还没有打卡和数字可看。"
    else:
        conclusion = f"{code} 未封账，最近一次汇总之后没有改配置、没有导入，数字是新的。"
    progress = None if closed else punch_progress_note(wb, today)
    if progress:
        conclusion += progress + "。"
    if close_check == "not_ended" and started:
        conclusion += "周期还没结束，结束后才能封账。"
    elif close_check == "unavailable":
        conclusion += "这次没查到封账检查（可能没有权限或暂时连不上），封账前在 HR.C 界面确认。"
    if readiness:
        if not readiness["canClose"]:
            conclusion += "暂时不能封账：" + "、".join(readiness["blockers"]) + "。"
        else:
            # 能封不等于该封：封账会定格当前数字，过时、没复核、有配置问题时要先说清再封
            punch_gap = any(r == PUNCH_NOT_IMPORTED or r.startswith(PUNCH_PARTIAL_PREFIX) for r in reasons)
            todo = (["补导打卡"] if punch_gap else []) + ([("重算" if any(r != NOT_SUMMARIZED for r in reasons) else "汇总")] if reasons else []) \
                + ([f"复核 {readiness['unreviewedEmployees']} 人"] if readiness["unreviewedEmployees"] else []) \
                + ([f"处理班次与打卡不符 {readiness['shiftMismatchPendingEmployees']} 人 {readiness['shiftMismatchPendingDays']} 天"] if readiness["shiftMismatchPendingDays"] > 0 else []) \
                + (["处理配置问题"] if setup else [])
            conclusion += ("可以封，但建议先：" + "、".join(todo) + "。" if todo else "可以封账。") + "封账只能在 HR.C 界面做。"
    basis = (f"汇总 {wb.get('summarizedEmployees', 0)} 人（{local_time(wb.get('summarizedAtUtc')) or '尚未汇总'}）；异常 {wb.get('issueDays', 0)} 天、涉及 {wb.get('issueEmployees', 0)} 人；"
             + (f"最后一次重算：{last_run['status']}，成功 {last_run['succeeded']} 天、失败 {last_run['failed']} 天；" if last_run else "还没重算过；")
             + ("配置问题：" + "、".join(f"{k} {v}" for k, v in setup.items()) if setup else "没有配置问题")
             + (f"；未复核 {readiness['unreviewedEmployees']} 人" if readiness and readiness["unreviewedEmployees"] else "")
             + (f"；班次与打卡不符待处理 {readiness['shiftMismatchPendingEmployees']} 人 {readiness['shiftMismatchPendingDays']} 天" if readiness and readiness["shiftMismatchPendingDays"] > 0 else "")
             # 还没开始的周期里「没导过」是常态，不是待办
             + ("；数据齐备度" + ("" if started else "（周期还没开始，以下仅作记录）") + "：" + "；".join(f"{c['kind']} {c['coverage']}" + (f"（{'，'.join(c['hints'])}）" if c["hints"] else "") for c in coverage) if coverage else ""))
    nxt = "已封账，不能重算；要改数字得先在 HR.C 界面重开周期。" if closed else (
        ("只差汇总：用 hrc_recalculate（summarize_only=true）汇总这个月后再看月报。" if all(r == NOT_SUMMARIZED for r in reasons) else stale_action(reasons).replace("要新数字先重算这个月。", "用 hrc_recalculate 重算这个月后再看月报。")) if reasons else "可以直接看月报或导出。" if started else "周期开始后再来看。") + (" 配置问题用 hrc_list_setup_issues 看明细。" if setup else "")
    if readiness and readiness["unreviewedEmployees"]:
        nxt += " 未复核的人逐个看明细（hrc_list_period_issues）；" + CONFIRM_HINT
    if readiness and not readiness["canClose"]:
        if "有重算正在跑" in readiness["blockers"]:
            nxt += " 重算正在跑，等它跑完再看。"
        if "有排班还在排队重排" in readiness["blockers"]:
            nxt += " 有排班还在排队重排，等重排完成再看。"
    return ToolOutcome(four_parts(f"你问的是 {code}", conclusion, basis, nxt), structured)


SPEC = ToolSpec(name="hrc_get_period_status", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA,
                permission="Attendance.Periods", handler=run)
