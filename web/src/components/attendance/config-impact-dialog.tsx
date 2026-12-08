import { useLocalization } from "@jcoder-stack/abp-react/react";
import { TriangleAlert } from "lucide-react";
import { createContext, type ReactNode, useCallback, useRef, useState } from "react";
import type { JcStackAttendancePolicyConfigChangeImpactDto } from "@/api/models";
import { toDateInput } from "@/components/attendance/time";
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

/** 没有已核算日就没有要确认的事：改了判定字段但一天都没算过（新建的组、从没排过班的班次），弹窗是纯噪音。 */
export function isImpactEmpty(
  impact: JcStackAttendancePolicyConfigChangeImpactDto | undefined | null,
): boolean {
  return !impact?.changedFields?.length || (impact.days ?? 0) === 0;
}

export interface ConfirmImpact {
  /** 弹出影响面确认框，等用户回答；true 表示继续保存。空影响面直接放行，不弹窗。 */
  confirm: (
    impact: JcStackAttendancePolicyConfigChangeImpactDto | undefined,
    title: string,
  ) => Promise<boolean>;
  /** 挂在页面上的确认框；必须渲染，否则 confirm 永远不会 resolve。 */
  dialog: ReactNode;
}

export const ConfirmImpactContext = createContext<ConfirmImpact["confirm"]>(() => {
  throw new Error("ConfirmImpactContext provider missing");
});

function ChangedFieldsSection(props: { changedFields: string[] }) {
  const L = useLocalization();
  return (
    <div className="space-y-1">
      <p className="font-medium text-sm">{L("App::ConfigImpactChangedFields")}</p>
      <ul className="list-inside list-disc text-muted-foreground text-sm">
        {props.changedFields.map((field) => (
          // `::` 前是资源名 Attendance；这个后端资源的键本身也一贯带 `Attendance:` 前缀
          // （同错误码 `Attendance:010101` 那套惯例），两段叠在一起才是真正的键。
          <li key={field}>{L(`Attendance::Attendance:ConfigField:${field}`)}</li>
        ))}
      </ul>
    </div>
  );
}

function ScopeSection(props: { impact: JcStackAttendancePolicyConfigChangeImpactDto }) {
  const L = useLocalization();
  const { impact } = props;
  const period = `${toDateInput(impact.from)} ~ ${toDateInput(impact.to)}`;
  return (
    <div className="space-y-1">
      <p className="font-medium text-sm">{L("App::ConfigImpactScope")}</p>
      <p className="text-muted-foreground text-sm">
        {L("App::ConfigImpactAffected", impact.employees ?? 0, impact.days ?? 0)}
        <span aria-hidden> · </span>
        <span className="tabular-nums">{period}</span>
      </p>
    </div>
  );
}

export interface ConfigImpactDialogProps {
  open: boolean;
  title: string;
  impact: JcStackAttendancePolicyConfigChangeImpactDto | undefined;
  onSettle: (confirmed: boolean) => void;
}

export function ConfigImpactDialog(props: ConfigImpactDialogProps) {
  const L = useLocalization();
  const { impact } = props;
  const changedFields = impact?.changedFields ?? [];

  return (
    <AlertDialog
      open={props.open}
      onOpenChange={(open) => {
        if (!open) props.onSettle(false);
      }}
    >
      <AlertDialogContent className="sm:max-w-lg">
        <AlertDialogHeader>
          <AlertDialogTitle className="flex items-center gap-2">
            <TriangleAlert aria-hidden className="shrink-0 text-muted-foreground" size={16} />
            {props.title}
          </AlertDialogTitle>
          <AlertDialogDescription>{L("App::ConfigImpactConsequence")}</AlertDialogDescription>
        </AlertDialogHeader>

        {changedFields.length > 0 && <ChangedFieldsSection changedFields={changedFields} />}
        {impact !== undefined && <ScopeSection impact={impact} />}

        <AlertDialogFooter>
          <AlertDialogCancel>{L("App::ConfigImpactCancel")}</AlertDialogCancel>
          <AlertDialogAction onClick={() => props.onSettle(true)}>
            {L("App::ConfigImpactConfirm")}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}

/**
 * promise 式的影响面确认：`await confirm(impact, title)` 拦在保存之前，调用点因此能写成
 * 一条直线（预览 → 确认 → 提交），不用把流程拆进若干 state 与回调。
 *
 * 空影响面直接放行，不弹窗——这条判断放在这里而不是各调用点，两个页面才会完全一致。
 * resolver 放 ref 而不是 state：`confirm` 的身份要跨渲染稳定，好放进 mutation 的依赖里。
 */
export function useConfirmImpact(): ConfirmImpact {
  const [pending, setPending] = useState<{
    impact: JcStackAttendancePolicyConfigChangeImpactDto | undefined;
    title: string;
  } | null>(null);
  const resolverRef = useRef<((confirmed: boolean) => void) | null>(null);

  const confirm = useCallback(
    (impact: JcStackAttendancePolicyConfigChangeImpactDto | undefined, title: string) => {
      if (isImpactEmpty(impact)) return Promise.resolve(true);
      // 上一问还没答就被新的一问顶掉时，按取消结掉它，免得调用方的 await 永远悬着。
      resolverRef.current?.(false);
      return new Promise<boolean>((resolve) => {
        resolverRef.current = resolve;
        setPending({ impact, title });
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
      <ConfigImpactDialog
        open={pending !== null}
        title={pending?.title ?? ""}
        impact={pending?.impact}
        onSettle={settle}
      />
    ),
  };
}
