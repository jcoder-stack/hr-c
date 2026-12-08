import asyncio
import time

from ..backend import BackendError, HrcApi
from ..changes import resolve
from ..labels import label
from ..periods import _utc
from ..text import four_parts
from . import ToolOutcome, ToolSpec

SLEEP_SECONDS = 3
DONE = {2, 3, 4, "Completed", "CompletedWithErrors", "Abandoned"}
DESCRIPTION = ("按选定的月份重算考勤，并等到月报汇总真的刷完才报「算完了」；超时会给运行编号，下次带 run_id 只查进度。"
               "改完配置后用它；重算完后端会自动汇总月报，不用再汇总。只想重新汇总月报、不重算日结果时（例如人工纠正生效之后）带 summarize_only=true。"
               "已封账的月份会被拒绝；重算与只汇总要各自的权限，没有权限时后端会拒绝。")
INPUT_SCHEMA = {"type": "object", "properties": {"periods": {"type": "array", "items": {"type": "string"}, "description": "要重算的月份，如 [\"2026-08\",\"2026-09\"]"},
                "employees": {"type": "array", "items": {"type": "string"}, "description": "只算这些人（账号或姓名）；不传即整月"},
                "run_id": {"type": "string", "description": "只查这次运行的进度"}, "wait_seconds": {"type": "integer", "default": 90},
                "summarize_only": {"type": "boolean", "description": "true 时不重算日结果，只重新汇总 periods 里各月的月报"}}}
OUTPUT_SCHEMA = {"type": "object", "properties": {"months": {"type": "array", "items": {"type": "object"}}, "run": {"type": "object"}, "outcome": {"type": "string"},
                                                  "summaries": {"type": "array", "items": {"type": "object"}, "description": "summarize_only 时各月：period、employees、changed、uncalculatedDays、outcome"}}}


# 成功 + 跳过 + 失败才等于总天数；只报成功与失败时，HR 会以为差的那些天丢了
_SKIP_NOTE = "跳过的天不是出错：不在排班里的天（入职前、离职后、未分组）、人工核算组、已封账、打卡数据还没导到这天或当天还没结束的天，后端都不核算。"


def _counts(row: dict) -> str:
    return f"成功 {row['succeeded']} 天、跳过 {row['skippedDays']} 天、失败 {row['failed']} 天"


def _run_row(run: dict) -> dict:
    return {"runId": run.get("id"), "status": label("run_status", run.get("status")), "completed": run.get("status") in DONE, "totalDays": run.get("totalDays"),
            "succeeded": run.get("succeeded"), "skippedDays": run.get("skipped") or 0, "failed": run.get("failed"), "completedAtUtc": run.get("completedAtUtc"),
            # 错误码与异常原文不给模型：只留人和日子，原因去界面看
            "failedItems": [{k: it.get(k) for k in ("employeeId", "employeeName", "date")} for it in (run.get("failedItems") or [])[:10]]}


async def _wait_run(api, token, run_id, deadline) -> dict:
    run = await api.get_run(token, run_id)
    while run.get("status") not in DONE and time.monotonic() < deadline:
        await asyncio.sleep(SLEEP_SECONDS); run = await api.get_run(token, run_id)
    return run


async def _wait_summary(api, token, code, completed_at, deadline) -> bool:
    """Run 完成 ≠ 月报已更新：汇总是异步入队的。判据是周期的汇总时间晚于这次 Run 的完成时间。"""
    if completed_at is None:
        return False
    while True:
        p = await api.get_period(token, code)
        s = _utc(p.get("summarizedAtUtc"))
        if s is not None and s > completed_at:
            return True
        if time.monotonic() >= deadline:
            return False
        await asyncio.sleep(SLEEP_SECONDS)


async def _summarize(api: HrcApi, token: str, codes: list[str]) -> ToolOutcome:
    rows, lines, failed = [], [], False
    for code in codes:
        try:
            r = await api.summarize_period(token, code)
        except BackendError as err:
            failed = True
            rows.append({"period": code, "outcome": "error"})
            lines.append(f"{code} 没有汇总：{err.message}")
            continue
        row = {"period": code, "employees": r.get("employees", 0), "changed": r.get("changed", 0), "uncalculatedDays": r.get("uncalculatedDays", 0), "outcome": "done"}
        rows.append(row)
        lines.append(f"{code} 已汇总 {row['employees']} 人，其中 {row['changed']} 人的月报有变化。"
                     + (f"还有 {row['uncalculatedDays']} 个排班日没核算，月报里不含它们。" if row["uncalculatedDays"] else ""))
    pending = any(r.get("uncalculatedDays") for r in rows)
    return ToolOutcome(four_parts(f"汇总 {'、'.join(codes)}", "\n".join(lines), "只重新汇总，没有重算日结果。",
                                  "有未核算的日子要先重算（不带 summarize_only）。" if pending else "可以导出了。"),
                       {"summaries": rows, "outcome": "error" if failed and len(codes) == 1 else "done"}, is_error=failed and len(codes) == 1)


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    if arguments.get("summarize_only") is True:
        codes = [str(c).strip() for c in arguments.get("periods") or [] if str(c).strip()]
        if not codes:
            return ToolOutcome("只汇总也要给 periods：要汇总哪几个月。", {"outcome": "bad_input"}, is_error=True)
        return await _summarize(api, token, codes)
    wait = min(int(arguments.get("wait_seconds") or 90), 240)
    deadline = time.monotonic() + wait
    try:
        if arguments.get("run_id"):
            row = _run_row(await _wait_run(api, token, arguments["run_id"], deadline))
            return ToolOutcome(four_parts(f"运行 {row['runId']}", f"{row['status']}：{_counts(row)}（共 {row['totalDays']} 天）。",
                                          "只查了进度，没有新发起重算。" + _SKIP_NOTE, "完成后用 hrc_get_period_status 确认月报已更新。" if row["completed"] else f"还没完成，稍后再带 run_id={row['runId']} 查。"),
                               {"run": row, "outcome": "checked"})
        codes = [str(c).strip() for c in (arguments.get("periods") or []) if str(c).strip()]
        if not codes:
            return ToolOutcome("要重算哪些月份？给 periods（如 [\"2026-09\"]）。", {"outcome": "bad_input"}, is_error=True)
        ids = [e["id"] for e in await resolve.employees(api, token, list(arguments.get("employees") or []))] or None
    except resolve.ResolveError as err:
        return ToolOutcome(four_parts("重算", str(err), "员工解析没有通过，我不猜。", "说清是哪一位。"), {"outcome": "unresolved"})
    except BackendError as err:
        return ToolOutcome(f"没有完成：{err.message}", {"outcome": "error"}, is_error=True)

    months, lines = [], []
    for code in codes:
        try:
            p = await api.get_period(token, code)
            if p.get("status") in (1, "Closed"):
                months.append({"code": code, "skipped": "closed"}); lines.append(f"  {code}：已封账，重算与结算都会被拒绝。重开周期不在工具集里，需在 HR.C 界面操作。"); continue
            started = await api.recalculate_period(token, code, ids)
            run_ = await _wait_run(api, token, started["id"], deadline)
            row = _run_row(run_); row["code"] = code
            if not row["completed"]:
                row["summaryRefreshed"] = False; months.append(row)
                lines.append(f"  {code}：已发起，运行编号 {row['runId']}，尚未确认完成（{wait} 秒内没算完）。用同一工具带上 run_id 可查进度。"); continue
            row["summaryRefreshed"] = await _wait_summary(api, token, code, _utc(run_.get("completedAtUtc")), deadline)
            months.append(row)
            tail = "月报已更新。" if row["summaryRefreshed"] else "**月报汇总仍在后台进行**，稍后用 hrc_get_period_status 再查。"
            lines.append(f"  {code}：{row['status']}，{_counts(row)}（共 {row['totalDays']} 天）。{tail}")
            if row["failedItems"]:
                lines += [f"    失败：{it.get('employeeName')} {str(it.get('date', ''))[:10]}：核算出错" for it in row["failedItems"]]
                lines.append("    失败原因在 HR.C【周期工作台】的【最近重算】告警里点【查看失败明细】看；这些天还停在上一次的结果上。")
        except BackendError as err:
            months.append({"code": code, "skipped": "error", "message": err.message}); lines.append(f"  {code}：没有发起，{err.message}")
    return ToolOutcome(four_parts("重算 " + "、".join(codes) + (f"（只算 {len(ids)} 人）" if ids else ""), "\n".join(lines), "重算完成后后端自动汇总月报；这里等到汇总时间晚于本次运行完成时间才算更新。" + _SKIP_NOTE,
                                  "有失败项先看原因；月报确认更新后再导出。"), {"months": months, "outcome": "done"})


SPEC = ToolSpec(name="hrc_recalculate", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA, permission="Attendance.Calculation.Recalculate", handler=run,
                any_of=("Attendance.Periods.Summarize",))
