import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Loader2 } from "lucide-react";
import { useEffect, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceCorrectionsByEmployeeEmployeeIdQueryKey,
  getGetApiAttendanceCorrectionsQueryKey,
  usePostApiAttendanceCorrectionsConfirm,
  usePostApiAttendanceCorrectionsConfirmPreview,
} from "@/api/endpoints/correction/correction";
import { getGetApiAttendanceIssuesQueryKey } from "@/api/endpoints/issue/issue";
import { getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey } from "@/api/endpoints/period-summary/period-summary";
import type { JcStackAttendanceCorrectionConfirmPreviewDto as ConfirmPreviewDto } from "@/api/models";
import { abpErrorToFieldErrors } from "@/components/abp/crud/abp-form-errors";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import {
  CONFIRM_PREVIEW_REASON,
  CONFIRM_SKIP_REASON_KEYS,
  canSubmitConfirm,
} from "@/components/attendance/confirm-review";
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

export interface ConfirmDialogProps {
  onOpenChange: (open: boolean) => void;
  employeeId: string;
  employeeName?: string;
  periodCode: string;
  /** 要确认的日期；不传即这个人本周期全部可确认的异常日。 */
  dates?: string[];
}

function ConfirmPreview(props: { preview: ConfirmPreviewDto }) {
  const L = useLocalization();
  return (
    <DayPreviewList
      rows={(props.preview.confirmable ?? []).map((row) => ({
        date: row.date,
        // 班次不符的天确认后改按排班算，列出的数字是确认之后的，要说清楚
        label: row.confirmsSchedule ? `${row.verdict ?? ""}（${L("App::ConfirmSchedulesDay")}）` : (row.verdict ?? ""),
      }))}
      skipped={(props.preview.skipped ?? []).map((row) => ({
        date: row.date,
        label: row.reason === undefined ? "" : L(CONFIRM_SKIP_REASON_KEYS[row.reason]),
      }))}
      countKey="App::ConfirmPreviewCount"
      nothingKey="App::ConfirmNothing"
      skippedTitleKey="App::ConfirmSkippedTitle"
    />
  );
}

/**
 * 「确认无误」：HR 看过真实的异常日、认定不用改，留一条复核记录，不改任何数字。
 * 单天与整月共用：单天传 `dates`，整月不传。打开时先干跑一次，列出每天的判定与会被跳过的日子；
 * 渲染它时才挂载（调用方按需渲染），所以每次打开都是一次新的预览。
 */
export function ConfirmDialog(props: ConfirmDialogProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const { employeeId, periodCode, dates } = props;
  const [reason, setReason] = useState("");
  const [preview, setPreview] = useState<ConfirmPreviewDto | null>(null);
  const [previewFailed, setPreviewFailed] = useState(false);
  const [errors, setErrors] = useState<string[]>([]);

  const previewMutation = usePostApiAttendanceCorrectionsConfirmPreview();
  const confirmMutation = usePostApiAttendanceCorrectionsConfirm();
  const previewAsync = previewMutation.mutateAsync;
  const pending = confirmMutation.isPending;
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

  const confirmableCount = preview?.confirmable?.length ?? 0;
  const canSubmit = !pending && canSubmitConfirm(reason, confirmableCount);

  const submit = async () => {
    if (!canSubmit) return;
    try {
      const result = await confirmMutation.mutateAsync({
        data: { employeeId, periodCode, dates, reason: reason.trim() },
      });
      toast.success(L("App::ConfirmDone", result.confirmedCount ?? 0));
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
      // 封账与「没有可确认的日子」的拒绝都带具体说明，落在表单上比一条通用失败更指得出原因
      const messages = abpErrorToFieldErrors(error).map((item) => item.message);
      if (messages.length > 0) setErrors(messages);
      else showError(error);
    }
  };

  const titleKey =
    dates === undefined ? "App::ConfirmTitleAll" : dates.length === 1 ? "App::ConfirmTitleDay" : "App::ConfirmAction";
  return (
    <Dialog open onOpenChange={(open) => (open || pending ? undefined : props.onOpenChange(false))}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{L(titleKey)}</DialogTitle>
          <DialogDescription>
            {props.employeeName ? `${props.employeeName} · ` : ""}
            {/* 班次不符的天确认后改按排班算，「不改任何数字」对它们不成立 */}
            {L(
              preview?.confirmable?.some((day) => day.confirmsSchedule)
                ? "App::ConfirmHintWithSchedule"
                : "App::ConfirmHint",
            )}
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
            <ConfirmPreview preview={preview} />
          ) : previewFailed ? null : (
            <p className="flex items-center gap-2 text-sm text-muted-foreground">
              <Loader2 width={14} height={14} className="animate-spin" />
              {L("App::ConfirmPreviewLoading")}
            </p>
          )}

          <div className="space-y-2">
            <Label htmlFor="confirm-reason">{L("App::ConfirmReason")}</Label>
            <Textarea
              id="confirm-reason"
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
              {L("App::ConfirmSubmit")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
