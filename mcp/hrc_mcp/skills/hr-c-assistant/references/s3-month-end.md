# S3 Month-end close

HR say: "9 月能结账了吗" · "还差什么" · "月报导出来给薪资" · "帮我做一下月结" · "这个月还有哪些假勤在审批"

Ask first: which period.

Steps — stop after each and tell HR what is left:
1. `hrc_get_period_status` — data completeness, whether numbers are stale, and the close check.
2. `hrc_list_setup_issues` — configuration problems; fixing them is S4 / S6.
3. `hrc_list_period_issues` with `reviewed=false` — unresolved issue days; fixing them is S2. Without `view` it groups people by anomaly type once the period has ended. If the list is not complete (`truncated`, 「另有 N 人」, 「只列出前 N 行」), relay the summary first, then ask HR whether to go through it type by type, look at one person (`employee` with `view=days`, or `hrc_get_employee_period`), or export it as Excel with the same filters (`hrc_export` with kind=异常, passing the same department / group / types / reviewed / status; without filters it is the whole company's month); never present the first N rows as all of them. For each person, once HR has been through their days, ask whether to confirm the rest of that person's month (确认无误, `correction_confirm`, preview → HR's explicit yes → apply); never confirm without HR's yes, and never for several people at once. If a whole month was confirmed by mistake, `correction_confirm_revoke` withdraws it in one go (preview → HR's explicit yes → apply); the days go back to unreviewed and nothing needs recalculating, except 班次与打卡不符 days: their schedule confirmation is withdrawn too and they are recalculated automatically, so they go back to pending and drop out of attendance, hours and leave — tell HR before applying. If the revoke preview shows confirmations by more than one person, or days marked 确认人不详, ask HR whether to revoke the whole batch or only some dates before applying.
3b. Before closing, `hrc_list_adjusted_requests` to review the requests the policy changed (起步 / 取整 / 时刻零碎); HR decides, and there is nothing to fix unless the policy itself is wrong (`hrc_describe_config`). Rows marked 时刻零碎 often mean the employee filled in times off the grid: HR confirms with the employee and has the request corrected, then recalculates.
3c. Before closing, `hrc_list_pending_requests` to list requests still pending approval in WeCom; they do not count until approved and imported again. HR chases the approvers, then re-imports the requests. Rejected requests are not listed on purpose.
3d. Before closing, check `hrc_get_period_status` for 「处理班次与打卡不符 N 人 M 天」: days where the schedule and the punches disagree and nobody has handled it yet. Clear them first (S2: fix the schedule or confirm 确认无误, then recalculate). Closing is not blocked, but those days stay out of attendance, hours and leave in the monthly report and show in their own column 班次不符待处理(天), so the numbers will look short.
4. If numbers are stale, ask HR which months to recalculate; only after a yes call `hrc_recalculate`, then check `hrc_get_period_status` again.
5. When HR is ready: `hrc_export` (see S4 for scope).

Present: first line "能封账 / 不能封账"; then blockers and reminders as two lists.
Unreviewed days are handled with S2: a correction marks the day reviewed, and so does 确认无误 for days where the verdict stands and nothing needs correcting. To look at the evidence, `hrc_explain_day`. Chat cannot close or reopen; both are in 【周期工作台】. Use `hrc_how_to` for the exact steps.
