# S4 Import, change configuration, export

## Import a whole month
HR say: "导入 9 月的数据" · "传好了" · "导完了吗"
1. Ask which month. `hrc_bulk_import` with `month`; tell HR the deadline on the link (if a task is still open, the tool shows that task instead).
2. When HR says the files are uploaded: `hrc_bulk_import` with `wait_seconds=50`; relay blockers and warnings first. If the import card already shows the preview, answer in one or two sentences and do not restate it (if HR says they see no card, call `hrc_bulk_import` with `text=true` and relay the full text): HR can press 「开始导入」 on the card, and the card puts 「批量导入有结果了，帮我看看」 into the input when the import is done — then relay the result.
3. Removing a file, changing options: `hrc_preview_change` with `bulk_import_item` / `bulk_import_options` → wait for HR's yes → `hrc_apply_change`. Starting: once HR has seen the preview and says to start, that is the yes — call `bulk_import_start` and `hrc_apply_change` in the same turn and say in one sentence what is being started; do not read the preview again. If the month needs confirming, or the files or options changed after HR saw the preview, show the change and wait for HR's yes first.
4. Right after starting: call `hrc_bulk_import` with `wait_seconds=50` again until it reports a result or says the 5-minute wait is used up; then tell HR it is still running and check again only when HR asks. A progress card may refresh on its own in clients that show it.
5. New unbound accounts: `hrc_list_unbound_accounts` → `account_bind` (preview first).
Single-file import and rollback are in the HR.C UI 【导入】 page.

## Change configuration (groups, shifts, tags, rules, assignments, module settings, request policies)
HR say: "把他换到 A 组" · "白班改成 8 点半上班" · "给这几个人打上标签" · "12 月起迟到超 30 分钟算旷工" · "装配组 12 月 1 日起改成 9 点上班" · "加班从 18:30 起算" · "加班起步改成 1 小时" · "这次改错了，把 12 月那版删掉" · "打开有打卡但缺卡的班段照算工时" · "事假改成 1 小时起步"
A new group, or a whole new work pattern described in words: use S11 ([s11-group-setup.md](s11-group-setup.md)).
1. `hrc_describe_config` — read the current value (for module settings, `fields[].key` is the key to change).
2. Attendance group or shift: ask HR from which day the new rule starts, and pass it as `effective_from`; never pick a date for HR. A date that equals an existing version's start corrects that version. If HR wants every day to change, say that this rewrites already calculated history and get a clear yes; when the tool says the group or shift has versions, show HR the versions it lists and ask again. Shift-match windows and overtime numbers come from HR only.
   - "某考勤组从某天起几点上下班 / 打卡": HR name a group, but the hours live on its shift. Use `group_hours_update`; it finds the shift and adds a version from that day, so do not make HR look the shift up or create a version by hand.
     - Missing the day → ask. Only the start (or only the end) given → ask whether the other one moves too; never shift it yourself.
     - "几点开始打卡" can mean the work start (上班时间) or the earliest punch that counts (打卡窗口起): ask which one, unless HR said 上班. The window goes in `changes` (`punch_window_start` / `punch_window_end`).
     - The group uses several shifts → ask which. The shift is shared → relay the groups the tool lists and ask: 都改, or 只改这个组 (then HR also name the new shift and its code).
     - Relay 没跟着改的 (午休, 班内休息, 打卡窗口, 加班起算) and every 注意 line, and ask whether they change too before HR agree.
     - A day before today changes days already calculated: say so, as with any other version.
   - Shift: `shift_update`; a similar new shift: `shift_create` with `like`. The preview shows how the groups using it will judge lateness and overtime.
   - Overtime lives in two places: the start time is on the shift (`overtime_start_time`), the counting switch and the rounding / minimum / cap are on the group. Every shift in the group's pattern needs a start time before counting can be turned on: set the shifts first, one preview each. To change only some items of the group's rules use `overtime_changes` (the rest is kept); use `overtime_rules` only to set all three day types. 倍率 and 补偿方式 are stored but not used in the numbers; say so if HR ask for them.
   - Versions ("这个组什么时候改过" · "改错了，退回原来的"): `hrc_describe_config` with the exact name lists what each version changed. To correct a version pass its own start date; to remove one use `attendance_group_version_delete` / `shift_version_delete` — HR names which one, and must hear that it cannot be undone and that submitting recalculates by itself.
3. `hrc_preview_change` — relay the version line, the changes and the impact as given (module settings and request policies list how each change takes effect instead of a head count).
4. Wait for HR's yes → `hrc_apply_change`.
5. Ask which months to recalculate (or only re-summarise, when the tool says so) → `hrc_recalculate` after a yes.
Fields the tools cannot change (shift type, codes, deleting a whole group or shift, creating or deleting a request policy): point to the matching HR.C page via `hrc_how_to`.

## Export
HR say: "导出 9 月月报" · "把生产部的明细给我"
Ask: scope (everyone / department / group / one person) and format. Then `hrc_export`. Relay the tool's note about the link. Schedule anomalies of a period (people who punched without a schedule, and people whose punches do not match the scheduled shift, one row per person): kind 排班异常 with `period`.
