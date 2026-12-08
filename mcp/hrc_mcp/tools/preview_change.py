import re
from ..backend import BackendError, HrcApi
from ..changes import REGISTRY, kind_permissions, resolve
from ..changes import accounts, assignments, bulk_imports, bulk_makeup, calendars, config, corrections, creation, group_hours, overrides, request_policies, rules, settings, tags, termination, versions  # noqa: F401  注册 change_kind
from ..periods import parse_periods
from ..preview_store import PreviewStore
from ..text import four_parts
from . import ToolOutcome, ToolSpec

STORE = PreviewStore()

FOUR_WAYS = ("请选一条再重新预览：A/B 让某条规则优先（assignment_rule_prioritise：rule 是要排上面的规则，below 是被压的规则，各用「部门或标签 + 考勤组」描述）；"
             "C 把这些人从本规则排除（assignment_rule_exclude：rule 描述规则，employees 一次列全要排除的人，已有排除名单保留；排错了用 assignment_rule_include 加回）；D 只给这些人手工指定考勤组（assignment_batch）。")

# 新建时本条还没入库，没法「排序」，出路是改它自己的 priority，或从对方已有的规则里排除
CREATE_WAYS = ("请选一条再重新预览：A 调高本条的优先级（assignment_rule_create 里给更大的 priority，本条压过对方）；B 调低本条的优先级（给更小的 priority，本条让位给对方）；"
               "C 从对方那条已有规则里排除这些人（assignment_rule_exclude：rule 写成「目标 + 考勤组 + 生效期」，employees 一次列全）{opponents}；D 只给这些人手工指定考勤组（assignment_batch）。")

SIDE_WORDS = {"rule": "（这是要排上去的那条）", "below": "（这是要排到下面的那条）"}

GATE = "先把上面的影响原样讲给 HR，等 HR 明确同意再提交，不要替 HR 同意；同一轮讲完几条预览后，HR 一次明确同意可以覆盖这几条。"

DESCRIPTION = (
    "对一个拟改动跑预览：算出谁会落到哪个考勤组、谁会冲突、哪些未封账月份会受影响，**不提交**；没有冲突时返回 preview_token，交给 hrc_apply_change 提交。"
    "change_kind 决定改什么：" + "、".join(f"{k}（{v.params_doc}）" for k, v in REGISTRY.items()) + "。"
    "所有名字（考勤组、标签、部门、员工）都用中文名或企微账号，工具自己换成 id；同名会停下让你说清。"
    "改或排序已有分配规则时，不用 id，用 rule: {department 或 tag, group, effective_on?} 描述（部门写全路径，effective_on 用来在同一目标同一组的多条规则里按生效日挑）；"
    "若返回 outcome=multiple_rules，让 HR 按生效期选一条，把那个生效日填进 rule.effective_on 重新预览（候选里不给编号）。"
    "tag_remove_member 一次可以移出多个人和多个部门（employees、departments 都是列表），只能移出直接成员，有一个对不上整批都不做。"
    "除了考勤组、班次的某一版规则，不能删除任何东西，也不要用它把失效日改到过去来「等于删掉」。只读现状用 hrc_describe_config。"
    "做不到的事：姓名不对（录错、改名、两人同名）不在对话里处理，也不要让 HR 改花名册里的姓名重导——花名册按姓名认人，改了名会被当成另一个人；请 HR 联系系统管理员。部门、入职日期以 HR 花名册为准，改花名册后重导那个月；重开已封账周期在 HR.C 界面；其余删除都不经对话。"
)
INPUT_SCHEMA = {"type": "object", "properties": {"change_kind": {"type": "string", "enum": list(REGISTRY)}, "params": {"type": "object", "description": "按所选 change_kind 的写法给：参数名与工具说明里该 change_kind 括号内写的逐字一致，不要自己起名；不确定就先传空 params，工具会返回完整写法"}}, "required": ["change_kind", "params"]}
OUTPUT_SCHEMA = {"type": "object", "properties": {"changeKind": {"type": "string"}, "previewToken": {"type": "string"}, "blockedByConflicts": {"type": "boolean"},
                 "refused": {"type": "boolean"}, "outcome": {"type": "string"},
                 # shiftOptions / currentShifts 只在例外排班改成上班有天没给班次时给（全改不了被拒、或一部分改不了）：涉及的考勤组工作日用的班次、这些人当天现在排的班次与人数，供 HR 选
                 "impact": {"type": "object", "properties": {
                     "shiftOptions": {"type": "array", "items": {
                         "type": "object", "properties": {"group": {"type": "string"}, "shifts": {"type": "array", "items": {"type": "string"}}}, "required": ["group", "shifts"]}},
                     "currentShifts": {"type": "array", "items": {
                         "type": "object", "properties": {"shift": {"type": "string"}, "count": {"type": "integer"}}, "required": ["shift", "count"]}},
                     # 例外排班逐条明细放不下时才有：全部行的 Excel，一次性链接，与预览令牌无关
                     "detailDownload": {"type": "object", "properties": {"url": {"type": "string"}, "expiresInSeconds": {"type": "integer"}},
                                        "required": ["url", "expiresInSeconds"]}}}}}


def _show(value):
    """回显里不出现内部 id：规则描述去掉 rule_id，只剩 id 时说「已选定的那条规则」。"""
    if isinstance(value, dict) and "rule_id" in value:
        rest = {k: v for k, v in value.items() if k != "rule_id"}
        return rest or "已选定的那条规则"
    return value


async def _opponent_rules(api: HrcApi, token: str, impact: dict) -> list[dict]:
    """冲突里对方那几条已有规则，写成「目标 + 考勤组 + 生效期」，HR 和模型都不需要编号。"""
    from .describe.rules import rule_line as _rule_line
    wanted = {r["ruleId"]: r for c in impact.get("conflicts") or [] for r in c["rules"] if not r["isTarget"] and r.get("ruleId")}
    if not wanted:
        return []
    out = []
    for raw in await api.list_rules(token):
        r = wanted.get(raw["id"])
        if r is None:
            continue
        row = {"kind": "标签规则" if raw.get("tagId") else "部门规则", "target": r["target"], "group": r["group"], "priority": r["priority"],
               "includeSubDepartments": bool(raw.get("includeSubDepartments")), "effectiveDate": raw.get("effectiveDate"), "expiryDate": raw.get("expiryDate"), "excludedCount": 0}
        out.append({"target": r["target"], "group": r["group"], "effectiveDate": row["effectiveDate"], "expiryDate": row["expiryDate"], "line": _rule_line(row)})
    return out


_OPEN, _CLOSE = "（({[", "）)}]"


def allowed_params(doc: str) -> set[str] | None:
    """从参数说明里取顶层参数名（括号里的取值说明不算，句号后的用法说明不算）；说明里写了「任意上述字段」的返回 None，不查多余参数。"""
    if "任意上述字段" in doc:
        return None
    depth, top = 0, []
    for ch in doc:
        if ch in _OPEN:
            depth += 1
        elif ch in _CLOSE:
            depth = max(0, depth - 1)
        elif depth == 0:
            if ch == "。":
                break
            top.append(ch)
    return set(re.findall(r"[a-z_][a-z0-9_]*", "".join(top)))


async def run(api: HrcApi, token: str, arguments: dict) -> ToolOutcome:
    kind = REGISTRY.get(arguments.get("change_kind") or "")
    params = arguments.get("params") or {}
    if kind is None:
        return ToolOutcome(f"没有这种改动：{arguments.get('change_kind')}。可选：{'、'.join(REGISTRY)}", {"outcome": "bad_kind"}, is_error=True)
    # 批量补卡的条目在结论里逐条回显了，这里只给条数，不把整批原样再念一遍
    echo = f"{kind.name}：" + "，".join(f"{k}={len(v)} 条" if kind.name == "bulk_makeup" and k == "entries" and isinstance(v, list) else f"{k}={_show(v)}" for k, v in params.items())
    spec = f"{kind.name} 的参数写法：{kind.params_doc}"
    allowed = allowed_params(kind.params_doc)
    unknown = [k for k in params if allowed is not None and k not in allowed]
    if unknown:
        # 猜错参数名时一次说全，不让模型一个参数一个参数地试
        return ToolOutcome(f"不认识的参数：{'、'.join(unknown)}。{spec}", {"changeKind": kind.name, "outcome": "bad_params", "unknownParams": unknown}, is_error=True)
    try:
        periods = parse_periods(await api.list_periods(token)) if kind.needs_periods else []
        result = await kind.preview(api, token, params, periods)
    except resolve.RuleAmbiguous as err:
        lines = [f"{c['target']} → {c['group']}，{c['effectiveDate']} 起" + (f"至 {c['expiryDate']}" if c["expiryDate"] else "（不失效）")
                 + ("，含下级部门" if c["includeSubDepartments"] else "，不含下级") + f"，优先级 {c['priority']}" for c in err.candidates]
        return ToolOutcome(four_parts(echo, f"对得上的规则有 {len(lines)} 条：\n" + "\n".join(f"{i}. {t}" for i, t in enumerate(lines, 1)), "同一目标、同一考勤组下有多条规则，我不替你挑。",
                                      (f"请 HR 按生效期选一条{SIDE_WORDS[err.field] if kind.name == "assignment_rule_prioritise" else ""}，用 {err.field}.effective_on 重新预览。")),
                           {"changeKind": kind.name, "outcome": "multiple_rules", "field": err.field, "candidates": err.candidates}, is_error=True)
    except resolve.ResolveError as err:
        return ToolOutcome(four_parts(echo, str(err), "参数没有通过检查（名字对不上、有同名，或取值不合要求），我不猜。", f"按上面说的改好再预览。{spec}"), {"changeKind": kind.name, "outcome": "unresolved"})
    except KeyError as err:
        if not params:
            # 空 params 又缺必填参数，是在问写法，不是出错：照常返回写法；参数全可选的改动传空 params 本身就是一次预览
            return ToolOutcome(four_parts(f"{kind.name} 的参数写法", spec, "只返回了写法，没有跑预览。", "按这个写法填好 params 再预览。"),
                               {"changeKind": kind.name, "outcome": "params_doc", "paramsDoc": kind.params_doc})
        return ToolOutcome(f"缺参数 {err}。{spec}", {"changeKind": kind.name, "outcome": "bad_params"}, is_error=True)
    except BackendError as err:
        return ToolOutcome(four_parts(echo, f"预览没有通过：{err.message}", "后端拒绝了这个改动。", "按上面的原因调整后再预览。"), {"changeKind": kind.name, "outcome": "error"}, is_error=True)

    if result.block_reason == "unchanged":
        return ToolOutcome(four_parts(echo, result.text_summary, "名单本来就是这样，没有任何分配会变。", "没有要提交的改动。HR 想改别的人，告诉我再预览。"),
                           {"changeKind": kind.name, "blockedByConflicts": False, "refused": False, "impact": result.structured, "outcome": "unchanged"})
    if result.block_reason == "refused":
        return ToolOutcome(four_parts(echo, result.text_summary, result.refuse_basis or "系统会拒绝这个改动。", result.refuse_next or "按上面的原因调整后再预览。"),
                           {"changeKind": kind.name, "blockedByConflicts": False, "refused": True, "impact": result.structured, "outcome": "refused"})
    if result.blocked:
        ways, opponents = FOUR_WAYS, []
        if kind.name == "assignment_rule_create":
            opponents = await _opponent_rules(api, token, result.structured)
            ways = CREATE_WAYS.format(opponents="：" + "；".join(f"{o['line']}" for o in opponents) if opponents else "")
        return ToolOutcome(four_parts(echo, "有同档冲突，我不能就这样提交。\n" + result.text_summary, "冲突的人不会长出分配。", ways),
                           {"changeKind": kind.name, "blockedByConflicts": True, "impact": result.structured, "outcome": "blocked", **({"opponentRules": opponents} if opponents else {})})
    tok = STORE.issue(kind.name, result.payload, result.structured)
    if kind.name == "correction_confirm":
        # 班次与打卡不符的天确认时一并确认排班，会重算并计入出勤，「不改数字」对它们不成立
        basis = ("以上是提交后会发生的事；这几天不再出现在待复核里，标了确认排班的天会按排班重算，计入出勤、工时、请假与迟到、早退、旷工。"
                 if any(d.get("confirmsSchedule") for d in result.structured.get("confirmable") or [])
                 else "以上是提交后会发生的事；确认不改任何数字，只是这几天不再出现在待复核里。")
        next_step = GATE + f"HR 同意后用 hrc_apply_change 提交，preview_token = {tok}（10 分钟内有效、只能用一次）。"
    elif kind.name == "correction_confirm_revoke":
        basis = "以上是提交后会发生的事；这几天回到未复核，数字变化见上：只有班次与打卡不符的天会重算回到待处理。"
        next_step = GATE + f"HR 同意后用 hrc_apply_change 提交，preview_token = {tok}（10 分钟内有效、只能用一次）。"
    elif kind.name == "correction_revoke" and result.structured.get("reviewOnly"):
        basis = "以上是提交后会发生的事；撤销确认不改任何数字，这天回到未复核。"
        next_step = GATE + f"HR 同意后用 hrc_apply_change 提交，preview_token = {tok}（10 分钟内有效、只能用一次）。"
    elif kind.name.startswith("correction_"):
        # 纠正提交后后端自己重算受影响的那几天，不走 hrc_recalculate 那套按月重算
        basis, next_step = "以上是提交后会发生的事；后端会自动重算这几天并刷新月报。", GATE + f"HR 同意后用 hrc_apply_change 提交，preview_token = {tok}（10 分钟内有效、只能用一次）。"
    elif kind.name == "bulk_import_start" and not result.structured.get("monthToConfirm"):
        # 开始导入的内容就是 HR 刚看过的预览：HR 看完明确说开始，就是同意，不必再念一遍再问一次
        basis = "以上就是 HR 刚看过的那份导入预览。"
        next_step = ("HR 看过这份预览（卡片或你讲过的分析）后已经明确说了开始导入，这就是同意：同一轮直接用 hrc_apply_change 提交，"
                     f"对 HR 只说一句按什么开始，不要把预览再念一遍；preview_token = {tok}（10 分钟内有效、只能用一次）。"
                     "HR 还没明确说开始，或看过之后又改过月份、重算周期、移出过文件，就先讲变化，等 HR 明确同意再提交，不要替 HR 同意。")
    elif result.structured.get("autoRecalculates"):
        basis = "以上是提交后会发生的事；提交时系统自动重算。"
        next_step = GATE + f"HR 同意后用 hrc_apply_change 提交，preview_token = {tok}（10 分钟内有效、只能用一次）。"
    elif result.structured.get("afterApply"):
        # 模块设置、申请口径没有后端影响预览，生效方式逐项写在上面
        basis = "以上是提交后会发生的事；不会自动重算。"
        next_step = GATE + f"HR 同意后用 hrc_apply_change 提交，preview_token = {tok}（10 分钟内有效、只能用一次）。" + (
            "提交后按上面每项说的生效；要不要重算或重新汇总、哪几个月，由 HR 决定（hrc_recalculate）。" if result.structured.get("needsRecalculation") else "")
    elif result.structured.get("needsRecalculation") is False:
        # 影响面已核实为空（新建、或改动没碰到任何已核算的结果）：不给一个没有意义的重算提示
        basis = "以上是提交后会发生的事。"
        next_step = GATE + f"HR 同意后用 hrc_apply_change 提交，preview_token = {tok}（10 分钟内有效、只能用一次）。"
    else:
        basis = "以上是提交后会发生的事；数字不会自动重算。"
        next_step = GATE + f"HR 同意后用 hrc_apply_change 提交，preview_token = {tok}（10 分钟内有效、只能用一次）。提交后数字要重算才会变；要不要重算、什么时候重算由 HR 决定（重算用 hrc_recalculate）。"
    return ToolOutcome(four_parts(echo, result.text_summary, basis, result.next_prefix + next_step),
                       {"changeKind": kind.name, "previewToken": tok, "blockedByConflicts": False, "refused": False, "impact": result.structured, "outcome": "previewed"})


SPEC = ToolSpec(name="hrc_preview_change", description=DESCRIPTION, input_schema=INPUT_SCHEMA, output_schema=OUTPUT_SCHEMA, permission="Attendance.Assignments", handler=run, any_of=kind_permissions())
