import type {
  JcStackAttendanceScheduleBatchAssignmentChangeDto,
  JcStackAttendanceScheduleBatchAssignmentPlanDto,
} from "@/api/models";

export type BatchPlan = JcStackAttendanceScheduleBatchAssignmentPlanDto;
export type BatchChange = JcStackAttendanceScheduleBatchAssignmentChangeDto;

export interface BatchPlanGroup {
  /** 分组标题词条。 */
  titleKey: string;
  changes: BatchChange[];
}

export interface BatchPlanCounts {
  create: number;
  truncate: number;
  delete: number;
  /** 顺延与拆分出的后段合计：两者都是原手工分配在新区间之后接着生效，对 HR 是同一件事。 */
  postpone: number;
  /** 被覆盖规则分配涉及的人数；一人名下可能有多条规则分配同时被覆盖，所以不数条数。 */
  override: number;
}

export function batchPlanCounts(plan: BatchPlan | undefined): BatchPlanCounts {
  return {
    create: plan?.create?.length ?? 0,
    truncate: plan?.truncateManual?.length ?? 0,
    delete: plan?.deleteManual?.length ?? 0,
    postpone: (plan?.postponeManual?.length ?? 0) + (plan?.splitManual?.length ?? 0),
    override: plan?.overrideRuleEmployeeCount ?? 0,
  };
}

/**
 * 有人会导致整批被拒（关闭「截断」开关且与已有手工分配重叠）时不给确认按钮：
 * 后端会整批拒绝，让人按下去只是换一个报错。
 */
export function batchPlanRejected(plan: BatchPlan | undefined): BatchChange[] {
  return plan?.rejected ?? [];
}

/**
 * 逐人明细，空组不进结果——标题下挂个空列表只是噪音。拆分单列一组：它的前段已在截断组里，
 * 后段是一条新分配，与顺延（原分配整体挪到新区间之后）形态不同。
 */
export function batchPlanGroups(plan: BatchPlan | undefined): BatchPlanGroup[] {
  const groups: BatchPlanGroup[] = [
    { titleKey: "App::BatchPlanCreate", changes: plan?.create ?? [] },
    { titleKey: "App::BatchPlanTruncate", changes: plan?.truncateManual ?? [] },
    { titleKey: "App::BatchPlanPostpone", changes: plan?.postponeManual ?? [] },
    { titleKey: "App::BatchPlanSplit", changes: plan?.splitManual ?? [] },
    { titleKey: "App::BatchPlanDelete", changes: plan?.deleteManual ?? [] },
    { titleKey: "App::BatchPlanOverride", changes: plan?.overrideRule ?? [] },
  ];
  return groups.filter((group) => group.changes.length > 0);
}
