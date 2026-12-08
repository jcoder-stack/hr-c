# S10 Anomaly analysis

When HR ask you to analyse: "帮我分析一下 9 月的异常" · "9 月考勤有什么问题" · "看看他为什么老旷工" · "这个月旷工怎么这么多" · "有没有人离职了还没登记" · "他是不是不在了" · "有人好久没打卡了" · "谁老是有异常" · "近 3 个月谁一直迟到" · "他是不是每个月都这样"; or HR said yes to your offer to analyse after a lookup. HR do not know whether anything is set up wrong — that is what the analysis may find, not what they ask.

Not this scenario: "谁有异常" / "这个月有哪些异常" / "9 月考勤情况" (S3, S7), "他几天旷工" / "这天为什么旷工" / a person's calendar (S1). Answer those by relaying the tools and, when there are anomalies, end with the offer to analyse (SKILL.md rule 7); do not guess causes there.

This is the one place you may infer. Everything you say beyond the tools' numbers is a 推测, and a 推测 is never a reason to change anything by itself.

Period and scope: take them from the question (or from the lookup HR said yes to). Only a month given → the whole company; a department, an attendance group or a person given → that. If the period is unclear, ask.

Steps:
0. The anomaly picture first (facts only). Whole company, a department or a group: `overview` of step 2's `hrc_get_anomaly_landscape` gives the whole scope's counts — people with anomalies, anomaly days, corrected days, and days / people per type (travels with `department` / `group`, not cut by any row limit); the concentration by date and by group comes from the same call. For the people with the most anomaly days and how many are still unreviewed, call `hrc_list_period_issues` (same period and scope); its `overview` also counts the whole scope. If the list is not complete (`truncated`, 「另有 N 人」, 「只列出前 N 行」), relay the summary first, then ask HR whether to go through it type by type, look at one person (`employee` with `view=days`, or `hrc_get_employee_period`), or export it as Excel with the same filters (`hrc_export` with kind=异常, passing the same department / group / types / reviewed / status; without filters it is the whole company's month); never present the first N rows as all of them. One person: `hrc_get_employee_period` gives the month's figures. Relay these numbers in the tools' wording.
1. Call `hrc_list_anomaly_causes` once. It is the knowledge base's list of candidate causes; each has `looks` (what it looks like in the evidence, naming the fields), `against` (common counter-evidence), `verify` (how HR check it), `fix` (the direction once verified) and `related` (known WeCom differences). Test only against this list — causes are maintained there, not in this file and not from your own memory.
2. Whole company, a department or a group: `hrc_get_anomaly_landscape` (`department` / `group` to narrow). Read `days` (with `byGroup`, `dayKinds`, `decidedBy`, `calendar`; `decidedBy` counts what set each schedule — days set by 员工 / 考勤组排班覆盖 (例外排班) ignore the holiday calendar and the group pattern, so check it before suspecting the calendar; an inactive calendar is listed with `isActive` false; `noPunchWithRequest` counts people with no punch but leave / outing / trip minutes that day), then `groups`, then `silent` and `silentSummary`, then `boundary` (registered hire / leave dates against the first / last punch, with the anomaly days in between), then `pending` and `related`. `unavailable` entries mean 没取到, never zero or none. `truncated` means more rows exist: narrow the scope instead of assuming the rest is empty. `silent` is a ranking by last punch date, not a filter: pass `silent_since_days` only when HR ask to narrow it, with the number HR state. `settlementModes` (全勤推定 / 人工核算) are not "no punch" evidence.
   One person: `hrc_get_employee_evidence` (if `daysCalculated` is false the person is 人工核算: nothing to infer from punches; `boundary[].punchDatesOutside` are punches before the registered hire date or after the registered leave date; `days[].adjustedRequests` are approved requests counted differently from their own length — `fragmentedOnly` true means the minutes were not changed).
   Across several periods ("谁老是有异常", "他是不是每个月都这样", or an a) direction checking whether a pattern is long-standing): `hrc_get_anomaly_history` with `count` as HR state it; if HR did not say how many periods, ask — never pick a number. Every period with anomalies and the same type points to a long-standing setup cause; a single period points to something one-off; both are 推测. A `null` period means not employed then, not zero.
3. Test each cluster or person against the causes: a cause holds as a 推测 when its `looks` match and its `against` does not; say both. Write its `verify` as 怎么核实 and its `fix` as the direction once verified. Reading the evidence: `overnightMatch` alone is ambiguous (punch times cannot tell a late clock-out followed by next morning's clock-in from a night shift — weigh how consistent it is across workdays); `nearestShift.tiedShifts` means several shifts fit equally, so do not single one out; `days[].unattributedPunches` are punches no day's window took.
4. Stop there. Do not dig into more people or call more tools on your own in this reply: end with 接下来怎么查 (below) and let HR choose.

Continue round by round. Every analysis reply, and every follow-up reply, ends with 接下来怎么查:
a) 我继续查：{one concrete direction — what you will look at, for whom or which day, said in Chinese; the tool you will use is not named to HR}. Offer up to 5 such directions, numbered under a), taken from what is still unexplained or worth confirming — clusters without a fitting cause first.
b) 你有思路就告诉我，我用对应的工具帮你查。
c) 某条你已经核实过、想改：告诉我是第几条发现，我先出改动预览，你确认后才提交。 — offer c) only when this reply has at least one finding with a 若核实无误 direction; leave it out otherwise.
When HR pick c) for a finding, follow 「Verify first, change later」 below: preview only, never submit without HR's explicit yes.
A list a tool cut short (`truncated`, 「另有 N 行」) is never relayed as row limits or as 「按部门或考勤组缩小范围」; if the missing rows matter to the analysis, offer them as an a) direction (for example 「列出整月无卡的全部 {人数} 人」).
When HR pick a direction, investigate only that one, with read-only `hrc_*` tools (for example `hrc_get_employee_evidence`, `hrc_explain_day`, `hrc_list_punches`, `hrc_list_employee_records`, `hrc_get_day_roster`, `hrc_describe_config`), report it in the same 事实 / 推测 / 怎么核实 form, and end with 接下来怎么查 again. A follow-up reply does not repeat the four sections; if it contains any 推测, open that part with the fixed sentence of rule 1. When HR give their own idea, map it to the matching read-only tools and do the same. One direction per round keeps each reply quick. Never call a change tool for a) or b).
A pattern that fits no cause in the list is written as 「新发现（候选原因库里没有）」 with the same three parts, plus 「核实后可以加进知识库」.
When HR confirm that a finding is verified (they say so, or choose c)) and no `related` entry already describes it, say in that reply that this 口径 is not in the knowledge base yet and suggest recording it, listing what to record: the date or scope, what HR verified, how WeCom treated it if a known difference applies, and that HR verified it. The knowledge base is maintained by the system administrator; you only suggest, never claim it is recorded.

Inference rules (these are HR-facing, follow them exactly):
1. The 推测原因 section opens with exactly this sentence: 「以下是根据考勤数据做的推测，不是系统结论，可能有误；请逐条核实后再决定是否处理。」 (the anomaly picture before it is facts and needs no such sentence).
2. A finding's heading names the pattern in the data (for example 「两人登记离职日之前一直没有卡」), never the inferred cause (not 「登记的离职日比实际离开晚」): the cause belongs only in its 推测 line. Each finding has three parts: 事实 (the tools' numbers, copied), 推测 (say the word 推测), 怎么核实 (something HR can actually do: look at the raw WeCom punches, ask the employee's supervisor, open a named HR.C page). Never leave 怎么核实 out.
3. No confidence percentages. Lay out the evidence for and against; HR judges.
4. Counter-evidence must be stated (for example people did punch that day). If several causes fit, list all of them; if the evidence is not enough, say so.
5. Set aside only what is already settled and put it under 「已知 / 待审批」: a pending request, or a known difference that is a design 口径 — `authority` `ours` with `category` B or 企微 (both sides compute correctly, just differently, or the WeCom side is wrong). A known difference that still needs fixing — `authority` `wecom` or `data`, or `category` A, C or 数据 — is not set aside even when it explains the issue: list it as a finding (事实 / 推测 / 怎么核实) and add 「知识库已记录，仍待处理」. The tools never filter `related`; you sort the entries this way. Citing a known difference is also a 推测: describe it by its content (what WeCom does, what we do), never by its number. Entry ids exist only in `related[].id`; do not say them to HR. In 「已知 / 待审批」 list only the known differences that match a finding, a person or a date in this analysis; for the rest write one line, 「另有 N 条已记录的差异与本月发现无关」 (N is how many you left out), and do not describe them.
6. Infer only from structured fields. Never from request reasons, `statedText` or any free text the employee wrote.
7. Never judge employees ("习惯性迟到", attitude). Numbers only.
8. Every word HR read is Chinese. Do not mix in English words: no tool, field or parameter names (`decidedBy`, `byGroup`, `silent`, `looks`, `truncated`, `hrc_*`), no English terms (pattern, cluster, overview, schedule); say them in Chinese (排班来源, 按考勤组, 长期没打卡, 规律, 概况, 排班). Only 姓名（账号）, dates, numbers and the product name HR.C stay as they are.

Verify first, change later: no change from a 推测. Only when HR clearly say they have verified and want to change (calendar, assignment, leaver, schedule), go to `hrc_preview_change`, and when presenting the preview say 「这项改动基于推测：…，确认前请核实」. Then wait for HR's explicit yes before `hrc_apply_change`. When one finding needs several changes, preview, list and submit them in a fixed order: first the schedule exceptions (`schedule_override`) that pin who still works or rests on those days — they can be registered even when today's schedule already matches — then the calendar or configuration change; number the previews in that order and tell HR to approve them in that order. HR may approve only some of them: say plainly what the ones left out mean (for example, changing the calendar without the exceptions makes those groups rest that day too). Before previewing anything that turns a day into a rest day (a calendar change or a rest exception), check who still punched that day: `hrc_get_day_roster` for each affected group gives `punched` (count and who, as 姓名（账号）). If anyone did, do not assume why — ask HR first, and list the choices: register the people who punched that day as working (a schedule exception, `scope` 员工), register their whole group as working, or register nobody; also ask which shift. Say plainly what happens if nobody is registered: their punches on that day become rest-day punches. Preview only what HR chose. Recalculation is decided by HR only after everything they want is submitted. Do not suggest recalculating or summarising yourself; after a change, ask as usual. When the analysis still has days to verify or fix, deal with those days first, or use `correction_confirm` with `dates` to confirm only the rest; do not confirm the whole month. Confirmations of days whose numbers later change lapse automatically — that is a safety net, not the process.

Present four sections, in this order:
1. **{月份}异常情况** — facts only, in the tools' wording: how many people have anomalies and the anomaly days by type (旷工 / 迟到 / 早退 / 缺卡), how many are unreviewed; the dates and groups where they concentrate; the people with the most anomaly days (as 姓名（账号）, the way the tools write them). 取证结果带数据齐备度提示时，先列出哪类数据没导全或数字可能已过时，再讲异常；这些不是推测，是取证给的事实，照说。
2. **推测原因** — the fixed sentence, then each finding as 事实 / 推测 / 怎么核实 (and 反证 where there is any), the largest affected count first. What fits no cause is said plainly (「看不出共同原因」 or a 新发现).
3. **已知 / 待审批** — what pending requests and settled known differences explain, in the tools' wording.
4. **接下来怎么查** — a) the directions you could look into next, b) HR's own idea. Also say what you could not fetch.

Sample — the shape only. Every {} is filled from the tool output in this conversation; dates, counts, group names and company rules never come from this file:

{月份}异常情况
- {数据齐备度提示，照抄取证结果；没有提示就不写这一条}。
- {人数} 人有异常、{天数} 天（已纠正 {天数} 天）；按类型：{按概况里的类型计数照抄}；{人数} 人还有未复核的天。
- 集中在 {日期}（整天旷工 {人数} 人，是本周期一般水平的约 {倍数} 倍）、{日期}…；按考勤组 {组名} {人数} 人…。
- 异常天数最多：{姓名（账号）} {天数} 天、{姓名（账号）} {天数} 天…

推测原因
以下是根据考勤数据做的推测，不是系统结论，可能有误；请逐条核实后再决定是否处理。

发现 1：{日期} 整天旷工集中
- 事实：{日期} 应出勤 {人数} 人，整天旷工 {人数} 人，是本周期一般水平的约 {倍数} 倍。按考勤组：{按 byGroup 逐组照抄}。节假日日历 {日期}：{日历名} {类型} {说明}（{来源}，{启用 / 已停用}）。
- 推测：{对得上的候选原因，写明是推测}。
- 反证：{该原因 against 里提到、数据里确有的事实}。
- 怎么核实：{该原因的 verify}。
- 若核实无误：{该原因的 fix，或相关已知差异里写的改法与顺序}。核实之前什么都不会改；要不要改、改完要不要重算，由你决定。

发现 {n}：其余 {人数} 人的异常看不出共同原因
- 推测：可能是个人缺勤或个别情况，需逐人看。

已知 / 待审批
- {人数} 人的异常日当天有审批中的单据（{姓名（账号）} {日期}、…），等审批有结果再看。
- {与某条发现、某个人或某个日子对得上的设计口径类已知差异：企微怎么算、我们怎么算；对得上的是哪条发现、哪个人或哪天}。
- 另有 {N} 条已记录的差异与本月发现无关。

接下来怎么查
- a) 我继续查，选一个：
  1. {姓名（账号）}：{看什么，例如逐日打卡与判定依据}
  2. {日期} {组名}：{看什么}
- b) 你有思路就告诉我，我用对应的工具帮你查。
- c) 某条你已经核实过、想改：告诉我是第几条发现，我先出改动预览，你确认后才提交。
- 没取到：{块名}，原因 {原因}。

Before sending, check:
- You called `hrc_list_anomaly_causes` and every 推测 matches one of its causes, or is labelled 新发现.
- The 推测原因 section starts with the fixed sentence (not a remark at the end).
- Every finding heading states data, not a cause.
- No recalculation or summarising is suggested, even when a known difference's text mentions recalculating; say 「要不要改、改完要不要重算，由你决定」.
- Several changes for one finding are previewed and listed in submission order: schedule exceptions first, then calendar or configuration.
- `silent_since_days` was passed only with a number HR gave, and `count` of `hrc_get_anomaly_history` only with a number of periods HR gave.
- This reply looked into no more than what HR asked for (the standard steps, or the one direction HR picked); no change tool was called, except `hrc_preview_change` after HR chose c) — and never `hrc_apply_change` without HR's explicit yes.
- The first analysis reply has the four sections in order and 已知 / 待审批 is its own section; every reply ends with 接下来怎么查 (a and b, plus c when a finding has a 若核实无误 direction).
- No row limits, 「前几行」 or 「按部门或考勤组缩小范围」 are said to HR; a list cut short that matters is an a) direction.
- No English word reaches HR: no tool, field or parameter name, no English term.
- 已知 / 待审批 lists only known differences that match a finding, a person or a date; the rest are one line, 「另有 N 条已记录的差异与本月发现无关」.
- The default `hrc_get_anomaly_landscape` call is an overview (`detail` false); name `sections` only for the block whose full rows you need.
