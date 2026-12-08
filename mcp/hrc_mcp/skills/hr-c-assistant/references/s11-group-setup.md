# S11 Set up an attendance group by conversation

HR say: "帮我配一个考勤组" · "新开了个车间，白夜两班倒，单休" · "照着装配组再建一个" · "这个组改成大小周" · "考勤组不知道怎么填，你问我吧"

HR do not need to know field names. Ask in plain Chinese, a small batch (2–3 questions) at a time, and skip anything HR already said. Never mention parameter names.

1. `hrc_describe_config` for groups and shifts. Then ask whether an existing group is close: "有没有规则差不多的组？我可以照着建，只改不一样的。" Offer at most three candidates from the tool output whose pattern or shift matches what HR described; HR pick, not you.
2. Ask only what is still missing:
   - 排班: which days are rest days, same every week or alternating, one shift or rotating (how often). 大小周 and 轮换 need the week they start from: ask which Monday, do not pick one.
   - 班次: start and end times; overnight or not; the rest period inside it (a long shift with no rest is refused); 弹性班 also needs 2 or 4 punches a day; reuse an existing shift if its times, tolerance and punch window fit, and say which one.
   - Two or more shifts but nobody schedules people in advance: ask whether the shift is decided by punches (按打卡匹配班次), and ask for each shift's time window.
   - 迟到早退: how many minutes are tolerated (0 is a real answer, ask for it); whether being very late turns into 旷工, and if so the two numbers.
   - 加班: counted or not; if yes ask from what time on each shift (起算时刻), then 起步 / 精确到 / 取整方式 / 容忍 / 单日上限 for the three day types together ("三类日子一样吗？").
   - 补卡截止, 核算方式, 节假日日历: ask once, together; "没有要求" means leave it unset.
   - 谁在这个组: which department, tag or people, and from which day.
3. All numbers come from HR. A rule HR did not ask for stays unset; say so in one line ("没说的判罚和限制都不配"). Do not suggest usual values. Codes: ask HR for the code, or propose one and wait for a yes.
4. Before any preview, read back what you understood in one short list and let HR correct it.
5. Submit in this order, each with `hrc_preview_change` → HR's yes → `hrc_apply_change`: missing shifts (`shift_create`, with `like` when one is close) → the group (`attendance_group_create`, with `like` when HR picked a group to copy) → people (`assignment_rule_create` for a department or tag, `assignment_batch` for individuals). Each step needs the one before it applied.
   Changing an existing group: `attendance_group_update` (`pattern` switches the work pattern) and ask from which day it starts, as in S4. Only the hours change ("从 12 月 1 日起 9 点上班"): `group_hours_update`, see S4.
6. In the group preview relay the lists as given: 每天上什么班, 迟到早退会怎么判 and 加班会怎么算. Ask HR to check them against what they expect: "这两周的班对吗？8:11 到算迟到 11 分钟，是你要的吗？" (use the preview's own examples). Wrong → change it and preview again.
7. After the last step, say what was created, who is in it and from when, and ask about recalculation only if the tool says it is needed.

What chat cannot do (shift type or codes of an existing one, deleting anything, registering the WeCom rule name for the group): point to the page via `hrc_how_to`.
