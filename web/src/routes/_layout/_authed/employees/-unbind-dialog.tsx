import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { Loader2 } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import { getGetApiAttendanceEmployeesQueryKey } from "@/api/endpoints/employee/employee";
import {
  getGetApiAttendanceWecomAccountsQueryKey,
  usePostApiAttendanceWecomAccountsByEmployeeEmployeeIdUnbind,
} from "@/api/endpoints/we-com-account/we-com-account";
import type { JcStackAttendanceDirectoryUnbindAccountResultDto } from "@/api/models";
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
import { unbindResultBatchLinks } from "./-employee-form";

export interface UnbindDialogProps {
  employeeId: string;
  account: string;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}

/** 结果页最多列出的批次数：解绑不常跨很多批次，列太多反而挡住「知道了」按钮。 */
const MAX_RESULT_BATCH_LINKS = 10;

/**
 * 解绑企微账号：先确认，成功后同一个对话框切到结果态列出受影响批次。
 * 解绑不撤销已导入的打卡，误绑只能回滚这些批次后重新导入，所以结果态要把批次链接摆出来。
 */
export function UnbindDialog(props: UnbindDialogProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const [result, setResult] = useState<JcStackAttendanceDirectoryUnbindAccountResultDto | null>(
    null,
  );
  const unbindMutation = usePostApiAttendanceWecomAccountsByEmployeeEmployeeIdUnbind();
  const pending = unbindMutation.isPending;

  const close = () => {
    if (pending) return;
    props.onOpenChange(false);
  };

  const confirm = async () => {
    try {
      const response = await unbindMutation.mutateAsync({ employeeId: props.employeeId });
      toast.success(L("App::EmployeeUnbound"));
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceEmployeesQueryKey() });
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceWecomAccountsQueryKey() });
      setResult(response);
    } catch (error) {
      showError(error);
    }
  };

  const { links: batchLinks, hiddenCount: hiddenBatchCount } = unbindResultBatchLinks(result?.affectedBatches, MAX_RESULT_BATCH_LINKS);

  return (
    <AlertDialog
      open={props.open}
      onOpenChange={(open) => {
        if (!open) close();
      }}
    >
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>{L("App::EmployeeUnbind")}</AlertDialogTitle>
          {result === null ? (
            <AlertDialogDescription asChild>
              <div className="w-full space-y-3 text-sm">
                <div className="flex items-center justify-between gap-3 rounded-lg bg-muted px-3 py-2">
                  <span className="text-muted-foreground">{L("App::EmployeeExternalIds")}</span>
                  <span className="text-base font-medium break-all text-foreground">{props.account}</span>
                </div>
                <ul className="list-disc space-y-1 pl-5 text-left text-foreground">
                  <li>{L("App::EmployeeUnbindNoAutoBind")}</li>
                  <li>{L("App::EmployeeUnbindPunchesStay")}</li>
                </ul>
              </div>
            </AlertDialogDescription>
          ) : null}
        </AlertDialogHeader>

        {result !== null ? (
          <div className="space-y-2 text-sm">
            {batchLinks.length > 0 ? (
              <>
                <p>{L("App::EmployeeUnbindResultBatches")}</p>
                <div className="flex flex-col gap-0.5">
                  {batchLinks.map((batch) => (
                    <Link
                      key={batch.batchId}
                      to="/imports/$id"
                      params={{ id: batch.batchId }}
                      title={batch.fileName}
                      className="block truncate underline-offset-4 hover:underline"
                    >
                      {[batch.kindKey ? L(batch.kindKey) : batch.kindText, batch.fileName]
                        .filter(Boolean)
                        .join(" · ")}
                    </Link>
                  ))}
                  {hiddenBatchCount > 0 ? (
                    <span className="text-muted-foreground">
                      {L("App::EmployeeUnbindResultMoreBatches", hiddenBatchCount)}
                    </span>
                  ) : null}
                </div>
                <p className="text-muted-foreground">{L("App::EmployeeUnbindResultHint")}</p>
              </>
            ) : null}
          </div>
        ) : null}

        <AlertDialogFooter>
          {result === null ? (
            <>
              <AlertDialogCancel disabled={pending}>{L("Form:Cancel")}</AlertDialogCancel>
              <AlertDialogAction
                disabled={pending}
                onClick={(event) => {
                  // AlertDialogAction 默认点击即关闭：拦下默认行为，等解绑成功后切到结果态而不是直接关闭。
                  event.preventDefault();
                  void confirm();
                }}
              >
                {pending && <Loader2 width={14} height={14} className="animate-spin" />}
                {L("App::EmployeeUnbind")}
              </AlertDialogAction>
            </>
          ) : (
            <AlertDialogAction onClick={() => props.onOpenChange(false)}>
              {L("App::PlanAcknowledge")}
            </AlertDialogAction>
          )}
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}
