import { useLocalization } from "@jcoder-stack/abp-react/react";
import { TriangleAlert } from "lucide-react";
import { type ReactNode, useCallback, useEffect, useId, useRef, useState } from "react";
import type { Status } from "@/components/abp/table/status-badge";
import { StatusBadge } from "@/components/abp/table/status-badge";
import {
  canResolveByPriority,
  changeKindKey,
  changeReasonKey,
  type ConflictingRule,
  conflictCount,
  type ExpansionPlan,
  isPlanEmpty,
  needsConflictAcknowledgement,
  type PlannedChange,
  planSummary,
  type RuleConflict,
} from "@/components/attendance/expansion-plan";
import { formatPeriod } from "@/components/attendance/time";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";

const KIND_STATUS: Record<number, Status> = { 0: "success", 1: "info", 2: "warning", 3: "warning" };

/**
 * 「原组 → 新组」，缺的那一侧不补占位。
 *
 * 新建的人本来就没有本规则的分配，撤销之后也不再有——写成「未填写 → X」会让人以为有个叫
 * 「未填写」的组。
 */
function groupTransition(from: string | null | undefined, to: string | null | undefined): string {
  if (from && to) return `${from} → ${to}`;
  if (to) return `→ ${to}`;
  return from ?? "";
}

function ChangeRow(props: { change: PlannedChange }) {
  const L = useLocalization();
  const { change } = props;
  const kindKey = changeKindKey(change.kind);
  const reasonKey = changeReasonKey(change.reason);
  const groups = groupTransition(change.fromGroupName, change.toGroupName);

  return (
    <li className="space-y-1 border-border border-b py-2 text-sm last:border-b-0">
      <div className="flex flex-wrap items-center gap-2">
        <span>{change.employeeName || change.employeeNo || ""}</span>
        {change.departmentName && (
          <span className="text-muted-foreground text-xs">{change.departmentName}</span>
        )}
        {kindKey && (
          <StatusBadge status={KIND_STATUS[change.kind ?? 0] ?? "neutral"}>{L(kindKey)}</StatusBadge>
        )}
      </div>
      <div className="flex flex-wrap items-center gap-1 text-muted-foreground text-xs">
        {groups !== "" && (
          <>
            <span>{groups}</span>
            <span aria-hidden>·</span>
          </>
        )}
        <span className="tabular-nums">
          {formatPeriod(change.from, change.to, L("App::AssignmentNoExpiry"))}
        </span>
        {reasonKey && (
          <>
            <span aria-hidden>·</span>
            <span>{L(reasonKey)}</span>
          </>
        )}
      </div>
    </li>
  );
}

/**
 * 冲突的就地处置。动作直接改服务端状态并返回重算后的计划，对话框换上它——
 * 只弹一个 toast 的话，使用者无从确认那批人现在到底进不进这条规则。
 */
export interface ConflictActions {
  /** 让 `winner` 压过这条冲突里的其余规则（`all` 是该冲突涉及的全部规则，含 winner）。 */
  prioritise: (winner: ConflictingRule, all: ConflictingRule[]) => Promise<ExpansionPlan | undefined>;
  /** 把这个人从当前正在保存的规则里排除。 */
  exclude: (employeeId: string) => Promise<ExpansionPlan | undefined>;
}

function ConflictRow(props: {
  conflict: RuleConflict;
  actions: ConflictActions | undefined;
  busy: boolean;
  onRun: (run: () => Promise<ExpansionPlan | undefined>) => void;
}) {
  const L = useLocalization();
  const { conflict, actions, busy, onRun } = props;
  const rules = conflict.rules ?? [];
  const byPriority = canResolveByPriority(conflict);

  const label = (rule: ConflictingRule) =>
    [rule.targetName, rule.attendanceGroupName].filter(Boolean).join(" → ");

  return (
    <li className="space-y-1.5 border-border border-b py-2 text-sm last:border-b-0">
      <div className="flex flex-wrap items-center gap-2">
        <span>{conflict.employeeName || conflict.employeeNo || ""}</span>
        <StatusBadge status="warning">{L("App::PlanConflictBadge")}</StatusBadge>
      </div>
      <div className="text-muted-foreground text-xs">
        {rules.map((rule) => label(rule)).join("　/　")}
      </div>
      {actions !== undefined && (
        <div className="flex flex-wrap gap-2 pt-0.5">
          {byPriority &&
            rules.map((rule) => (
              <Button
                key={rule.ruleId}
                size="sm"
                variant="outline"
                disabled={busy}
                onClick={() => onRun(() => actions.prioritise(rule, rules))}
              >
                {L("App::PlanConflictPrioritise", rule.targetName ?? "")}
              </Button>
            ))}
          <Button
            size="sm"
            variant="ghost"
            disabled={busy}
            onClick={() => onRun(() => actions.exclude(conflict.employeeId ?? ""))}
          >
            {L("App::PlanConflictExclude")}
          </Button>
        </div>
      )}
    </li>
  );
}

function ConflictSection(props: {
  plan: ExpansionPlan | undefined;
  actions: ConflictActions | undefined;
  busy: boolean;
  onRun: (run: () => Promise<ExpansionPlan | undefined>) => void;
}) {
  const L = useLocalization();
  const conflicts = props.plan?.conflicts ?? [];
  if (conflicts.length === 0) return null;

  return (
    <section className="rounded-md border border-border p-3">
      <div className="flex items-start gap-2">
        <TriangleAlert aria-hidden className="mt-0.5 shrink-0 text-muted-foreground" size={16} />
        <div className="space-y-0.5">
          <p className="font-medium text-sm">{L("App::PlanConflictTitle")}</p>
          <p className="text-muted-foreground text-xs">
            {L("App::PlanConflictSummary", conflicts.length)}
          </p>
        </div>
      </div>
      <ul className="mt-2 max-h-48 overflow-y-auto">
        {conflicts.map((conflict) => (
          <ConflictRow
            key={conflict.employeeId}
            conflict={conflict}
            actions={props.actions}
            busy={props.busy}
            onRun={props.onRun}
          />
        ))}
      </ul>
    </section>
  );
}

/**
 * 保存预览才有的两个后果计数：逐人列表里看不出「压过了哪几条更具体的规则」，
 * 冲突列表里也分不出哪些是这次改动新带来的，保存前得单独点出来。
 */
function PlanWarnings(props: { plan: ExpansionPlan | undefined }) {
  const L = useLocalization();
  const overridden = props.plan?.overriddenMoreSpecificRules ?? 0;
  const newConflicts = props.plan?.newConflictEmployees ?? 0;
  if (overridden === 0 && newConflicts === 0) return null;

  return (
    <ul className="space-y-1 text-sm">
      {overridden > 0 && (
        <li className="flex items-start gap-2">
          <TriangleAlert aria-hidden className="mt-0.5 shrink-0 text-muted-foreground" size={16} />
          <span>{L("App::PlanOverridesMoreSpecificRules", overridden)}</span>
        </li>
      )}
      {newConflicts > 0 && (
        <li className="flex items-start gap-2">
          <TriangleAlert aria-hidden className="mt-0.5 shrink-0 text-muted-foreground" size={16} />
          <span>{L("App::PlanAddsConflictEmployees", newConflicts)}</span>
        </li>
      )}
    </ul>
  );
}

export interface ExpansionPlanDialogProps {
  open: boolean;
  title: string;
  /** 计划本身说不清的口径（如删除规则会怎么处理已生效的分配）。 */
  description?: string;
  plan: ExpansionPlan | undefined;
  /** 冲突的就地处置；不给则冲突只展示不提供动作。 */
  conflictActions?: ConflictActions;
  /** 用户的选择：确认为 true，取消或直接关掉为 false。 */
  onSettle: (confirmed: boolean) => void;
}

/**
 * 「确认前先看清楚会发生什么」：四计数一行加逐人变化列表，冲突另起一块。
 *
 * 计划为空时只留一个「知道了」——没有任何变化可确认，给确认按钮等于让人按一个空操作。
 */
export function ExpansionPlanDialog(props: ExpansionPlanDialogProps) {
  const L = useLocalization();
  const acknowledgeId = useId();
  // 就地处置会换掉计划，本地态优先于 props；每次开框重置，免得上一次的残留盖住新计划
  const [current, setCurrent] = useState<ExpansionPlan | undefined>(undefined);
  const [acknowledged, setAcknowledged] = useState(false);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (props.open) {
      setCurrent(undefined);
      setAcknowledged(false);
      setBusy(false);
    }
  }, [props.open]);

  const plan = current ?? props.plan;
  const empty = isPlanEmpty(plan);
  const changes = plan?.changes ?? [];
  const mustAcknowledge = needsConflictAcknowledgement(plan);
  const canConfirm = !mustAcknowledge || acknowledged;

  const run = useCallback(async (action: () => Promise<ExpansionPlan | undefined>) => {
    setBusy(true);
    try {
      const next = await action();
      if (next !== undefined) {
        setCurrent(next);
        // 冲突可能只消掉一部分，剩下的仍要重新确认
        setAcknowledged(false);
      }
    } finally {
      setBusy(false);
    }
  }, []);

  return (
    <AlertDialog
      open={props.open}
      onOpenChange={(open) => {
        if (!open) props.onSettle(false);
      }}
    >
      <AlertDialogContent className="sm:max-w-xl">
        <AlertDialogHeader>
          <AlertDialogTitle>{props.title}</AlertDialogTitle>
          <AlertDialogDescription>
            {empty
              ? L("App::RuleExpandedNone")
              : planSummary(plan, (created, updated, closed, revoked) =>
                  L("App::PlanSummary", created, updated, closed, revoked),
                )}
          </AlertDialogDescription>
        </AlertDialogHeader>

        {props.description !== undefined && (
          <p className="text-muted-foreground text-sm">{props.description}</p>
        )}

        <PlanWarnings plan={plan} />

        <ConflictSection
          plan={plan}
          actions={props.conflictActions}
          busy={busy}
          onRun={(action) => void run(action)}
        />

        {changes.length > 0 && (
          <ul className="max-h-64 overflow-y-auto">
            {changes.map((change, index) => (
              <ChangeRow key={`${change.employeeId}-${change.kind}-${index}`} change={change} />
            ))}
          </ul>
        )}

        {mustAcknowledge && (
          <label className="flex items-start gap-2 text-sm" htmlFor={acknowledgeId}>
            <Checkbox
              id={acknowledgeId}
              checked={acknowledged}
              onCheckedChange={(value) => setAcknowledged(value === true)}
            />
            <span>{L("App::PlanConflictAcknowledge", conflictCount(plan))}</span>
          </label>
        )}

        <AlertDialogFooter>
          {empty ? (
            <AlertDialogCancel>{L("App::PlanAcknowledge")}</AlertDialogCancel>
          ) : (
            <>
              <AlertDialogCancel>{L("Form:Cancel")}</AlertDialogCancel>
              <AlertDialogAction disabled={!canConfirm || busy} onClick={() => props.onSettle(true)}>
                {L("App::PlanConfirm")}
              </AlertDialogAction>
            </>
          )}
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}

export interface ConfirmPlan {
  /** 弹出计划确认框，等用户回答；true 表示继续执行。 */
  confirm: (
    plan: ExpansionPlan | undefined,
    title: string,
    description?: string,
    conflictActions?: ConflictActions,
  ) => Promise<boolean>;
  /** 挂在页面上的确认框；必须渲染，否则 confirm 永远不会 resolve。 */
  dialog: ReactNode;
}

/**
 * promise 式的计划确认：`await confirm(plan, title)` 拦在正式接口之前，调用点因此能写成
 * 一条直线（预览 → 确认 → 提交），不用把流程拆进若干 state 与回调。
 *
 * resolver 放 ref 而不是 state：`confirm` 的身份要跨渲染稳定，好放进 mutation 的依赖里。
 */
export function useConfirmPlan(): ConfirmPlan {
  const [pending, setPending] = useState<{
    plan: ExpansionPlan | undefined;
    title: string;
    description?: string;
    conflictActions?: ConflictActions;
  } | null>(null);
  const resolverRef = useRef<((confirmed: boolean) => void) | null>(null);

  const confirm = useCallback(
    (
      plan: ExpansionPlan | undefined,
      title: string,
      description?: string,
      conflictActions?: ConflictActions,
    ) => {
      // 上一问还没答就被新的一问顶掉时，按取消结掉它，免得调用方的 await 永远悬着。
      resolverRef.current?.(false);
      return new Promise<boolean>((resolve) => {
        resolverRef.current = resolve;
        setPending({ plan, title, description, conflictActions });
      });
    },
    [],
  );

  const settle = useCallback((confirmed: boolean) => {
    const resolve = resolverRef.current;
    resolverRef.current = null;
    setPending(null);
    resolve?.(confirmed);
  }, []);

  return {
    confirm,
    dialog: (
      <ExpansionPlanDialog
        open={pending !== null}
        title={pending?.title ?? ""}
        description={pending?.description}
        plan={pending?.plan}
        conflictActions={pending?.conflictActions}
        onSettle={settle}
      />
    ),
  };
}
