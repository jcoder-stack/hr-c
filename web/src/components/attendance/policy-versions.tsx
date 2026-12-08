import { useLocalization } from "@jcoder-stack/abp-react/react";
import { type QueryKey, useQueryClient } from "@tanstack/react-query";
import { Plus, Trash2 } from "lucide-react";
import { type ReactNode, useCallback, useState } from "react";
import { toast } from "sonner";
import type {
  JcStackAttendancePolicyPolicyVersionDto,
  ListResultDtoOfSkippedPeriodDto,
} from "@/api/models";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { VERSION_MODE, versionLookupDate } from "@/components/attendance/policy-version";
import { toDateInput } from "@/components/attendance/time";
import { FieldHint } from "@/components/form/field-layout";
import { FormCard } from "@/components/form/form-card";
import type { SheetFormMode } from "@/components/form/sheet-form";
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
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";

interface VersionedRecord {
  id?: string;
  rulesEffectiveFrom?: string | null;
  versions?: JcStackAttendancePolicyPolicyVersionDto[] | null;
}

/** 列表名称旁的「N 个版本」；只有一版时不占位。 */
export function VersionCountHint(props: { count: number | undefined }) {
  const L = useLocalization();
  if ((props.count ?? 0) < 2) return null;
  return (
    <span className="ml-2 text-xs text-muted-foreground">
      {L("App::VersionCount", props.count ?? 0)}
    </span>
  );
}

/**
 * 抽屉里切换、删除版本的动作。切换版本走 `open` 重开抽屉而不是 `form.reset`：
 * useAbpSheet 的 defaultValues 由它内部的 state 驱动，绕过它 reset 的值会在下一次渲染被拍回去。
 * 重开之后抽屉手里的记录就是所选的那一版，所以「今天在用的一版」要在从列表打开时另记。
 */
export function usePolicyVersionActions<TDto extends VersionedRecord>(opts: {
  open: (mode: SheetFormMode, record?: TDto) => Promise<void>;
  close: () => void;
  record: TDto | undefined;
  mode: SheetFormMode | undefined;
  fetchVersion: (id: string, params?: { date?: string }) => Promise<TDto>;
  deleteVersion: (
    id: string,
    params?: { effectiveFrom?: string; undatedVersion?: boolean },
  ) => Promise<ListResultDtoOfSkippedPeriodDto>;
  listKey: () => QueryKey;
}) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const showBackendError = useBackendErrorToast();
  const [todayFrom, setTodayFrom] = useState("");
  const [busy, setBusy] = useState(false);
  const { open, close, record, mode, fetchVersion, deleteVersion, listKey } = opts;

  // 进 AbpTable 的 columns memo 依赖，引用必须稳定
  const openFromList = useCallback(
    (nextMode: SheetFormMode, nextRecord?: TDto) => {
      setTodayFrom(toDateInput(nextRecord?.rulesEffectiveFrom));
      return open(nextMode, nextRecord);
    },
    [open],
  );

  const select = async (index: number) => {
    if (!record?.id || busy) return;
    const date = versionLookupDate(record.versions ?? [], index);
    setBusy(true);
    try {
      await open(mode ?? "view", await fetchVersion(record.id, date ? { date } : undefined));
    } catch (error) {
      showBackendError(error);
    } finally {
      setBusy(false);
    }
  };

  const remove = async () => {
    const effectiveFrom = toDateInput(record?.rulesEffectiveFrom);
    if (!record?.id || busy) return;
    setBusy(true);
    try {
      const skipped = (await deleteVersion(record.id, effectiveFrom ? { effectiveFrom } : { undatedVersion: true })).items ?? [];
      toast.success(L("App::VersionDeleted"));
      if (skipped.length)
        toast.warning(L("App::ConfigImpactSkipped"), {
          description: skipped.map((p) => p.periodCode).join("、"),
        });
      void queryClient.invalidateQueries({ queryKey: listKey() });
      close();
    } catch (error) {
      showBackendError(error);
    } finally {
      setBusy(false);
    }
  };

  return { openFromList, todayFrom, select, remove, busy };
}

/**
 * 编辑/查看抽屉顶部的「版本」卡片：下拉里选一版载入（版本再多卡片也不变高）；保存默认是修正正在看的这一版，点「新增版本」后改为从某天起另起一版。
 * 日期输入由页面用自己的表单字段渲染后传进来，校验错误因此仍走表单的字段通道。
 */
export function PolicyVersionsCard(props: {
  versions: JcStackAttendancePolicyPolicyVersionDto[];
  /** 表单当前载入那一版的生效日，空串即没有生效日的那一版。 */
  loadedFrom: string;
  todayFrom: string;
  readOnly: boolean;
  busy: boolean;
  /** 规则有没保存的修改：切换版本会重新载入表单，先问一句。 */
  dirty: boolean;
  saveMode: string;
  onSaveModeChange: (mode: string) => void;
  newDateField: ReactNode;
  onSelect: (index: number) => void;
  onDelete: () => void;
}) {
  const L = useLocalization();
  const [confirming, setConfirming] = useState(false);
  const [switchingTo, setSwitchingTo] = useState<number | null>(null);
  const label = (from: string) => from || L("App::VersionFromStart");
  const canDelete = !props.readOnly && props.versions.length > 1;
  const adding = props.saveMode === VERSION_MODE.New;
  const loadedIndex = props.versions.findIndex((v) => toDateInput(v.effectiveFrom) === props.loadedFrom);

  return (
    <FormCard title={L("App::Versions")} description={L("App::VersionsHint")}>
      <div className="flex flex-wrap items-center gap-2">
        <Select
          value={String(loadedIndex)}
          disabled={props.busy || props.versions.length < 2}
          onValueChange={(next) => {
            const index = Number(next);
            if (index === loadedIndex) return;
            if (props.dirty) setSwitchingTo(index);
            else props.onSelect(index);
          }}
        >
          <SelectTrigger aria-label={L("App::VersionPick")} className="min-w-64 flex-1">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {props.versions.map((version, index) => {
              const from = toDateInput(version.effectiveFrom);
              return (
                <SelectItem key={from || "start"} value={String(index)}>
                  <span className="tabular-nums">{label(from)}</span>
                  <span className="truncate text-muted-foreground">{version.name}</span>
                  {from === props.todayFrom && (
                    <StatusBadge status="success">{L("App::VersionInEffectToday")}</StatusBadge>
                  )}
                </SelectItem>
              );
            })}
          </SelectContent>
        </Select>
        {!props.readOnly && !adding && (
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={props.busy}
            onClick={() => props.onSaveModeChange(VERSION_MODE.New)}
          >
            <Plus width={14} height={14} />
            {L("App::VersionAdd")}
          </Button>
        )}
        {canDelete && !adding && (
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={props.busy}
            onClick={() => setConfirming(true)}
          >
            <Trash2 width={14} height={14} />
            {L("App::VersionDelete")}
          </Button>
        )}
      </div>

      {!props.readOnly &&
        (adding ? (
          <div className="space-y-3 rounded-md border border-dashed p-3">
            {props.newDateField}
            <FieldHint>{L("App::VersionModeNewHint")}</FieldHint>
            <Button
              type="button"
              variant="ghost"
              size="sm"
              onClick={() => props.onSaveModeChange(VERSION_MODE.Correct)}
            >
              {L("App::VersionAddCancel")}
            </Button>
          </div>
        ) : (
          <FieldHint>{L("App::VersionModeCorrectHint", label(props.loadedFrom))}</FieldHint>
        ))}

      <AlertDialog open={confirming} onOpenChange={setConfirming}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              {L("App::VersionDeleteTitle", label(props.loadedFrom))}
            </AlertDialogTitle>
            <AlertDialogDescription>{L("App::VersionDeleteConfirm")}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{L("App::VersionDeleteCancel")}</AlertDialogCancel>
            <AlertDialogAction onClick={props.onDelete}>{L("App::VersionDelete")}</AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      <AlertDialog open={switchingTo !== null} onOpenChange={(open) => !open && setSwitchingTo(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{L("App::VersionSwitchTitle")}</AlertDialogTitle>
            <AlertDialogDescription>{L("App::VersionSwitchConfirm")}</AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>{L("App::VersionSwitchCancel")}</AlertDialogCancel>
            <AlertDialogAction
              onClick={() => {
                if (switchingTo !== null) props.onSelect(switchingTo);
                setSwitchingTo(null);
              }}
            >
              {L("App::VersionSwitchDiscard")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </FormCard>
  );
}
