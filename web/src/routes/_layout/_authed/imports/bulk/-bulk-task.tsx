import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { type MutationKey, useQueryClient } from "@tanstack/react-query";
import { Loader2 } from "lucide-react";
import { type ReactNode, useCallback, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceBulkImportsActiveQueryKey,
  getGetApiAttendanceBulkImportsIdQueryKey,
  getPostApiAttendanceBulkImportsIdDiscardMutationOptions,
  usePostApiAttendanceBulkImportsIdDiscard,
} from "@/api/endpoints/bulk-import/bulk-import";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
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
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { AttendancePermissions } from "@/permissions";
import { IMPORT_KIND_KEYS } from "@/routes/_layout/_authed/imports/-imports";
import {
  type BulkItem,
  type BulkTask,
  bulkMutationErrorAction,
  bulkTaskScope,
} from "@/routes/_layout/_authed/imports/-bulk-imports";

/** 每个操作都返回最新的任务 DTO：直接写回缓存，免得等下一次轮询才看到变化；顺带让「进行中」横幅重取。
 *  写回前先取消在途的轮询：它发起得早、返回得晚，会拿旧状态盖掉刚写回的。 */
export function useWriteBulkTask(id: string) {
  const queryClient = useQueryClient();
  return useCallback(
    async (task: BulkTask) => {
      const queryKey = getGetApiAttendanceBulkImportsIdQueryKey(id);
      await queryClient.cancelQueries({ queryKey });
      queryClient.setQueryData(queryKey, task);
      await queryClient.invalidateQueries({
        queryKey: getGetApiAttendanceBulkImportsActiveQueryKey(),
      });
    },
    [queryClient, id],
  );
}

/** 操作失败后重取任务：界面可能落后于后端（别处已经开始、放弃或改了），不重取就还留着一个点了必败的按钮。 */
export function useRefreshBulkTask(id: string) {
  const queryClient = useQueryClient();
  return useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: getGetApiAttendanceBulkImportsIdQueryKey(id) });
  }, [queryClient, id]);
}

/** 操作失败的统一出口：状态已过期（别处开始、放弃、改过，或并发冲突）时重取并给一句中性提示，不弹错误；其余照常报错，再重取。 */
export function useBulkTaskFailure(id: string) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const refresh = useRefreshBulkTask(id);
  return useCallback(
    (error: unknown) => {
      if (bulkMutationErrorAction(error) === "refresh") toast.info(L("App::BulkImport:PageUpdated"));
      else showError(error);
      refresh();
    },
    [L, showError, refresh],
  );
}

/** 同一个动作已有请求在途时返回 true。mutate() 同步把 mutation 放进缓存，所以同一个 tick 里的第二次点击也能挡住。
 *  参数用生成代码的 get…MutationOptions()，免得手抄 mutationKey。 */
export function useMutationInFlight() {
  const queryClient = useQueryClient();
  return useCallback(
    (options: { mutationKey?: MutationKey }) =>
      options.mutationKey !== undefined &&
      queryClient.isMutating({ mutationKey: options.mutationKey }) > 0,
    [queryClient],
  );
}

/** 确认框：成功前不关，失败走 toast。AlertDialogAction 是 Radix Close，默认点击会抢在请求之前关掉本层，所以阻止默认行为。 */
export function ConfirmDialog(props: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  title: string;
  description: ReactNode;
  confirmLabel: string;
  onConfirm: () => Promise<void>;
  /** 动作已在进行时返回 true，重复点击直接丢弃。 */
  isDuplicate?: () => boolean;
  /** 接管失败处理；不传就只弹 toast。 */
  onError?: (error: unknown) => void;
}) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const [pending, setPending] = useState(false);

  const confirm = async () => {
    if (props.isDuplicate?.()) return;
    setPending(true);
    try {
      await props.onConfirm();
      props.onOpenChange(false);
    } catch (error) {
      (props.onError ?? showError)(error);
      // 任务状态已过期时再点一次也没用，关掉对话框，页面自己会刷到最新状态
      if (bulkMutationErrorAction(error) === "refresh") props.onOpenChange(false);
    } finally {
      setPending(false);
    }
  };

  return (
    <AlertDialog
      open={props.open}
      onOpenChange={(open) => {
        if (!open && !pending) props.onOpenChange(false);
      }}
    >
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>{props.title}</AlertDialogTitle>
          <AlertDialogDescription>{props.description}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel disabled={pending}>{L("Form:Cancel")}</AlertDialogCancel>
          <AlertDialogAction
            disabled={pending}
            onClick={(event) => {
              event.preventDefault();
              void confirm();
            }}
          >
            {pending && <Loader2 className="animate-spin" />}
            {props.confirmLabel}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}

/** 预览中与待确认时的【放弃】：同一个按钮与确认框。 */
export function DiscardTask(props: { id: string }) {
  const L = useLocalization();
  const write = useWriteBulkTask(props.id);
  const fail = useBulkTaskFailure(props.id);
  const inFlight = useMutationInFlight();
  const discard = usePostApiAttendanceBulkImportsIdDiscard(bulkTaskScope(props.id));
  const [open, setOpen] = useState(false);
  return (
    <PermissionGuard policy={AttendancePermissions.Imports.Create}>
      <Button type="button" variant="outline" onClick={() => setOpen(true)}>
        {L("App::BulkImport:Discard")}
      </Button>
      <ConfirmDialog
        open={open}
        onOpenChange={setOpen}
        title={L("App::BulkImport:Discard")}
        description={L("App::BulkImport:DiscardConfirm")}
        confirmLabel={L("App::BulkImport:Discard")}
        onConfirm={async () => write(await discard.mutateAsync({ id: props.id }))}
        isDuplicate={() => inFlight(getPostApiAttendanceBulkImportsIdDiscardMutationOptions())}
        onError={fail}
      />
    </PermissionGuard>
  );
}

export function KindText(props: { item: BulkItem }) {
  const L = useLocalization();
  const key = IMPORT_KIND_KEYS[props.item.kind ?? 0];
  return (
    <span>
      {key ? L(key) : props.item.kind}
      {props.item.sheet ? (
        <span className="ml-1 text-xs text-muted-foreground">{props.item.sheet}</span>
      ) : null}
    </span>
  );
}

/** 表格外框：与 data-table 同一套卡片外观（card + 1px border），只是没有分页与工具条。 */
export function TableFrame(props: { children: ReactNode }) {
  return <div className="overflow-hidden rounded-xl border bg-card">{props.children}</div>;
}

/** 琥珀色提示：alert 原语只有 default / destructive 两档，警告档用语义 token 自己上色。 */
export function WarningAlert(props: { children: ReactNode }) {
  return (
    <Alert className="text-status-warning">
      <AlertDescription className="text-status-warning">{props.children}</AlertDescription>
    </Alert>
  );
}
