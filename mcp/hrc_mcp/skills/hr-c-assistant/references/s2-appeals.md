# S2 An employee's appeal

HR say: "他说那天忘打卡了，8:52 到的" · "她那天其实请了半天假" · "这天算了吧，别判迟到" · "把上次那条纠正撤了"

Ask first: which day; the times; what HR wants (add a punch, add a leave/outing/trip, excuse the day, void a punch) — HR chooses, do not choose for them; leave type; the reason to record.

Steps:
1. `hrc_explain_day` — show how the day is judged now. Then `hrc_list_employee_records` for the period, to see the requests and corrections already on file, so you do not add a duplicate; to undo one, find it here first.
   - A pending (审批中) request for that day is not counted yet. Tell HR so, and let HR choose: wait for approval and re-import, or correct now.
   - For a request that crosses periods, `hrc_list_employee_records` shows the part counted in this period on a 其中计入 line; use that number, not the whole request's length, when judging what the period already covers.
   - A ⚠ 系统按…计 mark on a request means the system counted a different length than the request states (起步 / 取整); relay the reason as worded and do not add a correction to "fix" it, the rule is a configuration (`hrc_describe_config`).
   - When the employee says "I took 1 hour 5 minutes of leave" (not a whole or half hour), look first for a ⚠ 单据时刻零碎 mark on the request: it gives the start and end times. When fragmented time is the only reason the system counted the actual minutes, so nothing needs correcting; if a minimum is listed after it, the system counted at least the minimum, so relay the line as written.
   - Rows marked HR 纠正补录 are HR's own earlier corrections, not the employee's requests.
2. `hrc_preview_change` with the matching `correction_add_punch` / `correction_add_request` / `correction_excuse_day` / `correction_void_punch`. Relay the preview as given.
3. Stop. Wait for HR's explicit yes.
4. `hrc_apply_change`.
5. `hrc_explain_day` again to show the result.

If the evidence shows the verdict stands and nothing needs correcting, ask HR whether to mark the day 确认无误 instead — `correction_confirm`, numbers unchanged, same preview → yes → apply. It does not fix anything; use it only when HR agrees the verdict is right.
After going through a person's issue days one by one, ask HR whether to confirm the rest of that person's month too (`correction_confirm` without `dates` covers every remaining unreviewed issue day of the period; it is one person at a time). Relay the preview's list of days so HR sees exactly which ones, and wait for the yes.
A confirmation lapses on its own if the day's verdict later changes; the day then needs reviewing again. To withdraw one yourself: `correction_revoke`, numbers unchanged, the day goes back to unreviewed.
If a whole month was confirmed by mistake, `correction_confirm_revoke` withdraws all of that person's confirmations in one go (or just the `dates` HR names); numbers unchanged, nothing to recalculate. It still needs HR's explicit yes after the preview, one person at a time.
If the preview shows confirmations by more than one person, or days marked 确认人不详, ask HR whether to revoke the whole batch or only some dates before applying.

To withdraw a correction: `correction_revoke`, same preview → yes → apply.

Many missing punches at once (HR lists several people or days, e.g. from a sign-in sheet or WeCom's own records): one `bulk_makeup` preview instead of many `correction_add_punch`. Ask HR the reason and whether these count toward 补卡次数 (do not choose). Relay the preview's counts, skipped cards and errors as given; with any error nothing is added, so fix the entries HR names and preview again. After the yes, apply once; the system recalculates each person. If HR has the Excel 补卡表, send them to the web page instead (周期工作台 → 报表 → 批量补卡).

Present: conclusion first, then "before → after".
If HR wants a reply for the employee, quote the tool's wording only.
