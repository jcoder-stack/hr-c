import type {
  JcStackAttendanceScheduleConflictingRuleDto,
  JcStackAttendanceScheduleExpansionPlanDto,
  JcStackAttendanceSchedulePlannedChangeDto,
  JcStackAttendanceScheduleRuleConflictDto,
} from "@/api/models";

export type ExpansionPlan = JcStackAttendanceScheduleExpansionPlanDto;
export type PlannedChange = JcStackAttendanceSchedulePlannedChangeDto;
export type RuleConflict = JcStackAttendanceScheduleRuleConflictDto;
export type ConflictingRule = JcStackAttendanceScheduleConflictingRuleDto;

/** 后端枚举按序号下发（生成的模型只有 NUMBER_0…），序号即词条后缀的下标，顺序不能调。 */
const CHANGE_KINDS = ["Create", "UpdateExpiry", "Close", "Delete"] as const;
const CHANGE_REASONS = [
  "Joined",
  "GroupChanged",
  "ExpiryChanged",
  "NoLongerMember",
  "Excluded",
  "Left",
  "RuleDeleted",
  "ReplacedByThisRule",
  "YieldedToHigherPriority",
] as const;

export function changeKindKey(kind: number | undefined): string | undefined {
  const name = kind === undefined ? undefined : CHANGE_KINDS[kind];
  return name === undefined ? undefined : `App::ChangeKind:${name}`;
}

export function changeReasonKey(reason: number | undefined): string | undefined {
  const name = reason === undefined ? undefined : CHANGE_REASONS[reason];
  return name === undefined ? undefined : `App::ChangeReason:${name}`;
}

/**
 * 计划是否什么都不会发生。
 *
 * 只看逐人列表：后端的 created/updated/closed 不计 `Delete`（撤销尚未生效的分配），
 * 凭计数判空会把一批真实变更说成「已与规则一致」。
 *
 * 冲突也算「有话要说」：整条规则的人全部撞上冲突时 changes 是空的，但这恰恰是最该被看见的
 * 一种结果——判成空计划就只剩一个「知道了」，那批人不会进规则这件事一个字都不会出现。
 */
export function isPlanEmpty(plan: ExpansionPlan | undefined): boolean {
  return (plan?.changes?.length ?? 0) === 0 && conflictCount(plan) === 0;
}

/** 同时落在多条同档标签规则下、因而不会进本规则的人数。 */
export function conflictCount(plan: ExpansionPlan | undefined): number {
  return plan?.conflicts?.length ?? 0;
}

/**
 * 这份计划要不要拦一道显式确认。
 *
 * 冲突的人在没有部门规则、也没有默认组的租户里会整个失去排班（月报应出勤 0），
 * 后果配不上「列表里多一行」这个力度，所以有冲突就要求勾一次。
 */
export function needsConflictAcknowledgement(plan: ExpansionPlan | undefined): boolean {
  return conflictCount(plan) > 0;
}

/**
 * 这条冲突能不能靠「让某条规则优先」就地化解：只有全部涉事规则同档时才行。
 * 已经分出高低的不会被判成冲突，给了按钮也无事可做。
 */
export function canResolveByPriority(conflict: RuleConflict): boolean {
  const rules = conflict.rules ?? [];
  if (rules.length < 2) return false;
  return rules.every((rule) => (rule.priority ?? 0) === (rules[0]?.priority ?? 0));
}

/**
 * 「让一条规则优先」只需排到这一条之上：`PrioritiseAbove` 只抬高不降低，排到最高的落败规则
 * 之上即排到全部之上，所以预览与执行都只针对它一次，预览看到的就是完整影响。同为最高时取第一条。
 */
export function highestPriorityLoser(
  rules: ConflictingRule[],
  winnerId: string | undefined,
): ConflictingRule | undefined {
  let highest: ConflictingRule | undefined;
  for (const rule of rules) {
    if (rule.ruleId === winnerId) continue;
    if (highest === undefined || (rule.priority ?? 0) > (highest.priority ?? 0)) highest = rule;
  }
  return highest;
}

export interface PlanCounts {
  created: number;
  updated: number;
  closed: number;
  revoked: number;
}

/**
 * 按变化类型自己数一遍，不用后端的 created/updated/closed。
 *
 * 后端那三个数不含 `Delete`，于是「排除一个人」会显示成「新建 0 · 更新 0 · 关闭 0」压着一行
 * 「撤销」——摘要与明细自相矛盾。摘要与列表读的是同一份 `changes`，就不会再打架。
 */
export function planCounts(plan: ExpansionPlan | undefined): PlanCounts {
  const counts: PlanCounts = { created: 0, updated: 0, closed: 0, revoked: 0 };
  for (const change of plan?.changes ?? []) {
    if (change.kind === 0) counts.created += 1;
    else if (change.kind === 1) counts.updated += 1;
    else if (change.kind === 2) counts.closed += 1;
    else if (change.kind === 3) counts.revoked += 1;
  }
  return counts;
}

/** 四计数一行，文案拼装交给调用方（这层不碰 i18n）。 */
export function planSummary(
  plan: ExpansionPlan | undefined,
  format: (created: number, updated: number, closed: number, revoked: number) => string,
): string {
  const { created, updated, closed, revoked } = planCounts(plan);
  return format(created, updated, closed, revoked);
}
