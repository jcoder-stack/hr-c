import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Loader2 } from "lucide-react";
import { useEffect, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceCorrectionsByEmployeeEmployeeIdQueryKey,
  getGetApiAttendanceCorrectionsQueryKey,
  usePostApiAttendanceCorrectionsConfirmRevoke,
  usePostApiAttendanceCorrectionsConfirmRevokePreview,
} from "@/api/endpoints/correction/correction";
import { getGetApiAttendanceIssuesQueryKey } from "@/api/endpoints/issue/issue";
import { getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey } from "@/api/endpoints/period-summary/period-summary";
import type { JcStackAttendanceCorrectionRevokeConfirmPreviewDto as RevokePreviewDto } from "@/api/models";
import { abpErrorToFieldErrors } from "@/components/abp/crud/abp-form-errors";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import {
  CONFIRM_PREVIEW_REASON,
  canSubmitConfirm,
  revokeConfirmNote,
  revokeConfirmSkipKey,
} from "@/components/attendance/confirm-review";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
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
import { Textarea } from "@/components/ui/textarea";
import { DayPreviewList } from "@/routes/_layout/_authed/periods/$code/-day-preview-list";
import { invalidateNoRecords } from "@/routes/_layout/_authed/periods/$code/-wecom-no-record";

const MAX_REASON_LENGTH = 512;

export interface RevokeConfirmationsDialogProps {
  onOpenChange: (open: boolean) => void;
  employeeId: string;
  employeeName?: string;
  periodCode: string;
  /** 要撤销确认的日期；不传即这个人本周期的全部确认。 */
  dates?: string[];
}

function RevokePreview(props: { preview: RevokePreviewDto }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const unknownLabel = L("App::RevokeConfirmedByUnknown");
  return (
    <DayPreviewList
      rows={(props.preview.revocable ?? []).map((row) => ({
        date: row.date,
        label: row.verdict ?? "",
        note: revokeConfirmNote(row.confirmedByName, row.confirmedAtUtc, timeZone, unknownLabel),
      }))}
      skipped={(props.preview.skipped ?? []).map((row) => {
        const key = revokeConfirmSkipKey(row.reason);
        return { date: row.date, label: key ? L(key) : "" };
      })}
      countKey="App::RevokeConfirmationsPreviewCount"
      nothingKey="App::RevokeConfirmationsNothing"
      skippedTitleKey="App::RevokeConfirmationsSkippedTitle"
    />
  );
}

/**
 * 撤销这个人的「确认无误」，给了 `dates` 只撤那几天，不给撤本周期全部：只撤确认，同一天的补卡等纠正不动，数字不变。
 * 打开时先干跑一次，列出会撤销的日子与跳过的日子；渲染它时才挂载，所以每次打开都是新的预览。
 */
export function RevokeConfirmationsDialog(props: RevokeConfirmationsDialogProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const { employeeId, periodCode, dates } = props;
  const [reason, setReason] = useState("");
  const [preview, setPreview] = useState<RevokePreviewDto | null>(null);
  const [previewFailed, setPreviewFailed] = useState(false);
  const [errors, setErrors] = useState<string[]>([]);

  const previewMutation = usePostApiAttendanceCorrectionsConfirmRevokePreview();
  const revokeMutation = usePostApiAttendanceCorrectionsConfirmRevoke();
  const previewAsync = previewMutation.mutateAsync;
  const pending = revokeMutation.isPending;
  const datesKey = JSON.stringify(dates ?? null);

  useEffect(() => {
    let cancelled = false;
    previewAsync({
      data: {
        employeeId,
        periodCode,
        dates: JSON.parse(datesKey) as string[] | null,
        reason: CONFIRM_PREVIEW_REASON,
      },
    })
      .then((result) => {
        if (!cancelled) setPreview(result);
      })
      .catch((error) => {
        if (cancelled) return;
        setPreviewFailed(true);
        const messages = abpErrorToFieldErrors(error).map((item) => item.message);
        if (messages.length > 0) setErrors(messages);
        else showError(error);
      });
    return () => {
      cancelled = true;
    };
  }, [previewAsync, employeeId, periodCode, datesKey, showError]);

  const revocableCount = preview?.revocable?.length ?? 0;
  const canSubmit = !pending && canSubmitConfirm(reason, revocableCount);

  const submit = async () => {
    if (!canSubmit) return;
    try {
      const result = await revokeMutation.mutateAsync({
        data: { employeeId, periodCode, dates, reason: reason.trim() },
      });
      toast.success(L("App::RevokeConfirmationsDone", result.revokedCount ?? 0));
      await Promise.all([
        queryClient.invalidateQueries({
          queryKey: getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey(periodCode, employeeId),
        }),
        queryClient.invalidateQueries({
          queryKey: getGetApiAttendanceCorrectionsByEmployeeEmployeeIdQueryKey(employeeId),
        }),
        queryClient.invalidateQueries({ queryKey: getGetApiAttendanceCorrectionsQueryKey() }),
        queryClient.invalidateQueries({ queryKey: getGetApiAttendanceIssuesQueryKey() }),
        invalidateNoRecords(queryClient, periodCode),
      ]);
      props.onOpenChange(false);
    } catch (error) {
      // 封账与「没有可撤销的确认」的拒绝都带具体说明，落在表单上比一条通用失败更指得出原因
      const messages = abpErrorToFieldErrors(error).map((item) => item.message);
      if (messages.length > 0) setErrors(messages);
      else showError(error);
    }
  };

  return (
    <Dialog open onOpenChange={(open) => (open || pending ? undefined : props.onOpenChange(false))}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{L(dates ? "App::RevokeConfirmationsSubmit" : "App::RevokeConfirmationsAction")}</DialogTitle>
          <DialogDescription>
            {props.employeeName ? `${props.employeeName} · ` : ""}
            {L("App::RevokeConfirmationsHint")}
          </DialogDescription>
        </DialogHeader>

        <form
          className="space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            void submit();
          }}
        >
          {errors.length > 0 ? <FormErrorSummary errors={errors} /> : null}

          {preview ? (
            <RevokePreview preview={preview} />
          ) : previewFailed ? null : (
            <p className="flex items-center gap-2 text-sm text-muted-foreground">
              <Loader2 width={14} height={14} className="animate-spin" />
              {L("App::RevokeConfirmationsPreviewLoading")}
            </p>
          )}

          <div className="space-y-2">
            <Label htmlFor="revoke-confirmations-reason">{L("App::RevokeConfirmationsReason")}</Label>
            <Textarea
              id="revoke-confirmations-reason"
              value={reason}
              maxLength={MAX_REASON_LENGTH}
              onChange={(event) => setReason(event.target.value)}
            />
            <p className="text-xs text-muted-foreground">{L("App::CorrectionReasonHint")}</p>
          </div>

          <DialogFooter>
            <Button
              type="button"
              variant="ghost"
              disabled={pending}
              onClick={() => props.onOpenChange(false)}
            >
              {L("Form:Cancel")}
            </Button>
            <Button type="submit" disabled={!canSubmit}>
              {pending ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
              {L("App::RevokeConfirmationsSubmit")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
