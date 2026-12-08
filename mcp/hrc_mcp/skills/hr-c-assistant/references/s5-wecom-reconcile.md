# S5 Reconcile with WeCom

HR say: "企微说他实际出勤 21 天，你们怎么是 20" · "企微迟到 3 次，你们只有 2 次" · "这是企微 9 月月报的几个人，帮我对一下"

Ask first: which month, then for each number who, which metric, the value, the unit, and where it came from (WeCom monthly report or punch details). HR may paste a whole table: take every row they care about.

Steps:
1. Several numbers (or several people): one `hrc_reconcile_metrics` call with all the rows (`employee`, `metric`, `their_value`, optional `their_unit`). When WeCom's report shows both a count and the minutes for the same thing, pass them as two rows in the same call (e.g. metric 迟到次数 with the count and 迟到 with the minutes) — counts and minutes are different metrics, never convert one into the other. Monthly metrics only; if the tool says there are too many rows, ask HR to split them — do not drop rows yourself. Your first line repeats how many rows you passed so HR can check it.
2. For rows the tool reports as differing with no known difference, call `hrc_reconcile_metrics` in its single-number form (`employee`, `metric`, `their_value`) for that person and metric with exactly what HR gave.
3. One number only, or a single day's result: the single-number form of `hrc_reconcile_metrics` directly (`metric` 当天结果 with `date`; why a day was judged so: `hrc_explain_day`).
4. If the tool finds no known difference, go day by day with `hrc_explain_day`.
5. For a person on 人工核算 or 全勤推定 the tools say they do not compare the figures the settlement mode does not compute (all figures for 人工核算; punch-based figures for 全勤推定) — pass that on as worded and point HR to their manual settlement sheet; do not look for a difference.
6. If it still cannot be explained, tell HR to send it to the system administrator to record as a new difference.

Present: conclusion first (the counts the tool gives), then the rows as the tool lists them, then the calculation for any row you drilled into. Rows the tool could not match to a person or metric are passed on as the tool words them.

## HR sends the whole WeCom monthly report

HR say: "这是企微 9 月的整张月报，帮我全部对一遍" (many people, many columns).

The WeCom numbers must come from HR's own file exactly as exported: never fill in, correct or round a cell yourself. The file itself does not go through this conversation (HR uploads it in the browser); only the comparison result, which names people, does.

Steps:
1. Ask which month, then call `hrc_reconcile_link` with that period and give HR the link. The link only works over https and expires; until then HR can upload again and a new upload replaces the previous one; HR opens it and uploads the exported xlsx or csv (one file).
2. When HR says it is uploaded, ask HR to read you what the page showed: how many people were recognised and which columns will be compared, skipped or unrecognised. Check the headcount against what HR expects. Stop only for columns the page lists as unrecognised: tell HR which ones and do not guess. If the headcount or columns look wrong, have HR fix the file and upload again through the same link (a new upload replaces the old one).
3. Call `hrc_reconcile_metrics` once with `period` and `upload` (the `uploadId` from the link). The whole sheet is compared in one go: no batches, no `last_batch`, no `seen_accounts`, and the people who are in HR.C but not in the sheet come with it (staff without a WeCom account are listed by name). If the tool says no summaries exist for the month, ask HR whether to summarize first; do not summarize without a yes. If it says the upload is missing, expired or already used, ask HR for a new link with `hrc_reconcile_link`; the upload is deleted after a successful comparison and kept after a failed one, so a failure can be retried with the same `upload`.
4. Give the whole-report summary first. If the tool opens with a stale-numbers warning, say it first and suggest summarizing before comparing; the comparison itself is still valid for the current numbers.
5. Known differences: the tool groups them by entry (claim, headcount, accounts) and does not list them person by person; if HR asks about one person's figures, use the single-number form of `hrc_reconcile_metrics` for that person and column. Say which side is the reference, as the tool words it. People under 人工核算 are listed as not compared; people under 全勤推定 are compared on the non-punch columns and listed separately with the tool's note that punch columns were skipped.
6. For the "needs checking" people, take the largest gaps first (a handful, not everyone) and drill in with the single-number form of `hrc_reconcile_metrics`, `hrc_get_employee_evidence`, `hrc_list_anomaly_causes`. Offer to continue with the next ones instead of running through all of them.
7. Facts first, then guesses. Anything beyond what a tool returned is labelled 推测 with its basis and how HR can verify it; use only the tools' evidence and never invent a cause. Close with: anything still unexplained should go to the system administrator to record as a new difference.

Fallback only when the browser upload cannot be used (HR cannot open the link, no https): read the table HR pastes, confirm the month and header row, and call `hrc_reconcile_metrics` with `people` (one entry per person: `account` plus the columns by their header names, at most 100 people per call). Say how many batches you will run; on the last batch only, pass `last_batch: true` and `seen_accounts` (every account from the earlier batches) so the tool can list who is only in HR.C, and add up the counts of all batches yourself. Blank cells (`--` or empty) are passed as they are. Then continue from step 4.

Present: the whole-report summary line, then the known differences, then the people to check with both sides' numbers, then the deep-dive findings. Pass on tool wording for unmatched columns and people.
