import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Loader2 } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import { getGetApiAttendanceEmployeesQueryKey } from "@/api/endpoints/employee/employee";
import {
  getGetApiAttendanceWecomAccountsQueryKey,
  useGetApiAttendanceWecomAccountsAccountBindPreview,
  usePostApiAttendanceWecomAccountsAccountBind,
} from "@/api/endpoints/we-com-account/we-com-account";
import { abpErrorMessage } from "@/components/abp/crud/abp-form-errors";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { loadEmployeeOptions } from "@/components/attendance/lookups";
import { formatPeriod } from "@/components/attendance/time";
import { Combobox } from "@/components/combobox/combobox";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { Button } from "@/components/ui/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import { IMPORT_KIND_KEYS } from "@/routes/_layout/_authed/imports/-imports";
import { rowsByKindSummary } from "@/routes/_layout/_authed/wecom-accounts/-wecom-accounts";

export interface BindDialogProps {
  account: string;
  seenNames: string[];
  open: boolean;
  onOpenChange: (open: boolean) => void;
}

/**
 * 把企微账号绑定到员工：选人，看补入影响，再确认。
 *
 * 绑定会把暂存行经原导入器写进去，写错了只能解绑再回滚批次重导，所以照登记离职的规矩先干跑：
 * 预览没回来、或那名员工已有别的账号时不让确认。
 */
export function BindDialog(props: BindDialogProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const [employeeId, setEmployeeId] = useState("");

  const previewQuery = useGetApiAttendanceWecomAccountsAccountBindPreview(
    props.account,
    { employeeId },
    { query: { enabled: props.open && employeeId !== "" } },
  );
  const bindMutation = usePostApiAttendanceWecomAccountsAccountBind();

  // 换人后若命中之前那人的缓存，刷新期间的旧预览不能放行确认
  const preview =
    employeeId !== "" && previewQuery.isSuccess && !previewQuery.isFetching
      ? previewQuery.data
      : undefined;
  const currentAccount = preview?.employeeCurrentAccount ?? "";
  const pending = bindMutation.isPending;

  const close = () => {
    if (pending) return;
    props.onOpenChange(false);
  };

  const submit = async () => {
    if (!preview || currentAccount !== "") return;
    try {
      const result = await bindMutation.mutateAsync({
        account: props.account,
        data: { employeeId },
      });
      const message = L(
        "App::WecomAccountBound",
        result.created ?? 0,
        result.updated ?? 0,
        result.skippedClosed ?? 0,
      );
      // 补入只更新原批次，周期的核算结果不会跟着变，HR 不重算就看不到这些打卡
      const descriptions = [
        (result.batchIds ?? []).length > 0 ? L("App::WecomAccountRecalcHint") : undefined,
        (result.skippedOther ?? 0) > 0
          ? L("App::WecomAccountBoundOtherSkipped", result.skippedOther)
          : undefined,
      ].filter((line): line is string => line !== undefined);
      toast.success(message, {
        description: descriptions.length > 0 ? descriptions.join(" ") : undefined,
      });
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceWecomAccountsQueryKey() });
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceEmployeesQueryKey() });
      props.onOpenChange(false);
    } catch (error) {
      showError(error);
    }
  };

  const rowsSummary = preview
    ? rowsByKindSummary(preview.rowsByKind, (kind) =>
        IMPORT_KIND_KEYS[kind] ? L(IMPORT_KIND_KEYS[kind]) : String(kind),
      )
    : "";
  const employeeLabel = preview
    ? [preview.employeeName, preview.archiveNo].filter(Boolean).join(" · ")
    : "";

  return (
    <Dialog open={props.open} onOpenChange={(open) => (open ? undefined : close())}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>{L("App::WecomAccountBindTitle", props.account)}</DialogTitle>
          {props.seenNames.length > 0 ? (
            <DialogDescription>
              {L("App::WecomAccountBindNames", props.seenNames.join(L("App::ListSeparator")))}
            </DialogDescription>
          ) : null}
        </DialogHeader>

        <form
          className="space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            void submit();
          }}
        >
          {previewQuery.isError ? (
            <FormErrorSummary
              errors={[abpErrorMessage(previewQuery.error) ?? L("Crud:OperationFailed")]}
            />
          ) : null}

          <div className="space-y-2">
            <Label htmlFor="wecom-account-bind-employee">{L("App::WecomAccountEmployee")}</Label>
            <Combobox
              id="wecom-account-bind-employee"
              value={employeeId === "" ? undefined : employeeId}
              onChange={(value) => setEmployeeId(value ?? "")}
              loadOptions={loadEmployeeOptions}
              disabled={pending}
            />
          </div>

          <div className="space-y-1 rounded-lg border border-border bg-card p-3 text-sm">
            <p className="text-xs text-muted-foreground">{L("App::WecomAccountBindPreview")}</p>
            {preview ? (
              <>
                <p>{employeeLabel}</p>
                {currentAccount !== "" ? (
                  <p className="text-destructive">
                    {L("App::WecomAccountEmployeeHasAccount", currentAccount)}
                  </p>
                ) : null}
                <p className="tabular-nums">
                  {rowsSummary
                    ? L("App::WecomAccountRowsToReplay", rowsSummary)
                    : L("App::WecomAccountNoPendingRows")}
                </p>
                {preview.dataFrom || preview.dataTo ? (
                  <p className="tabular-nums">
                    {L("App::WecomAccountDataRange", formatPeriod(preview.dataFrom, preview.dataTo, "—"))}
                  </p>
                ) : null}
                {/* 封账周期的行一条都不会写，不写出来 HR 会以为绑完这几个月的账也补齐了 */}
                {(preview.closedRows ?? 0) > 0 ? (
                  <p className="tabular-nums text-muted-foreground">
                    {L("App::WecomAccountClosedRows", preview.closedRows ?? 0)}
                  </p>
                ) : null}
              </>
            ) : employeeId === "" ? (
              <p className="text-muted-foreground">{L("App::WecomAccountPickEmployee")}</p>
            ) : previewQuery.isError ? null : (
              <p className="flex items-center gap-2 text-muted-foreground">
                <Loader2 width={14} height={14} className="animate-spin" />
                {L("App::WecomAccountPreviewLoading")}
              </p>
            )}
          </div>

          <DialogFooter>
            <Button type="button" variant="ghost" disabled={pending} onClick={close}>
              {L("Form:Cancel")}
            </Button>
            <Button type="submit" disabled={pending || !preview || currentAccount !== ""}>
              {pending ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
              {L("App::WecomAccountConfirmBind")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
