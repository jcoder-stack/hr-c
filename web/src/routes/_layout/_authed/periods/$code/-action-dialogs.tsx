import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Loader2 } from "lucide-react";
import { useState } from "react";
import {
  useGetApiAttendancePeriodsCodeCloseReadiness,
  usePostApiAttendancePeriodsCodeClose,
  usePostApiAttendancePeriodsCodeReopen,
  usePostApiAttendancePeriodsCodeSummarize,
} from "@/api/endpoints/period/period";
import type { JcStackAttendanceSettlementSummarizeResultDto } from "@/api/models";
import { postApiAttendancePeriodsCodeReopenBodyReasonMax } from "@/api/schemas/period/period";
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
import { ReasonDialog } from "@/routes/_layout/_authed/periods/$code/-reason-dialog";

interface ConfirmFooterProps {
  pending: boolean;
  label: string;
  onConfirm: () => void;
}

function ConfirmFooter(props: ConfirmFooterProps) {
  const L = useLocalization();
  return (
    <AlertDialogFooter>
      <AlertDialogCancel disabled={props.pending}>{L("Form:Cancel")}</AlertDialogCancel>
      <AlertDialogAction
        disabled={props.pending}
        onClick={(event) => {
          // AlertDialogAction 是 Radix Close：默认点击会在同一事件里关闭本层，
          // 抢在请求发出之前收掉对话框。阻止默认行为，成功后才由调用方关闭。
          event.preventDefault();
          props.onConfirm();
        }}
      >
        {props.pending && <Loader2 className="animate-spin" />}
        {props.label}
      </AlertDialogAction>
    </AlertDialogFooter>
  );
}

export interface SummarizeDialogProps {
  code: string;
  employees: number;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onDone: (result: JcStackAttendanceSettlementSummarizeResultDto) => void | Promise<void>;
}

export function SummarizeDialog(props: SummarizeDialogProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const [pending, setPending] = useState(false);
  const summarize = usePostApiAttendancePeriodsCodeSummarize();

  const confirm = async () => {
    setPending(true);
    try {
      const result = await summarize.mutateAsync({ code: props.code });
      await props.onDone(result);
      props.onOpenChange(false);
    } catch (error) {
      showError(error);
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
          <AlertDialogTitle>{L("App::WorkbenchSummarize")}</AlertDialogTitle>
          <AlertDialogDescription>
            {props.employees === 0
              ? L("App::WorkbenchSummarizeConfirmAll")
              : L("App::WorkbenchSummarizeConfirm", props.employees)}
          </AlertDialogDescription>
        </AlertDialogHeader>
        <ConfirmFooter
          pending={pending}
          label={L("App::WorkbenchSummarize")}
          onConfirm={() => void confirm()}
        />
      </AlertDialogContent>
    </AlertDialog>
  );
}

export interface CloseDialogProps {
  code: string;
  employees: number;
  uncalculatedDays: number;
  unreviewedEmployees: number;
  /** 还没导入花名册的月份，如 "2026-11"；有值时后端会拒绝封账，这里先说清楚。 */
  rosterMissing: string | null;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onDone: (result: JcStackAttendanceSettlementSummarizeResultDto) => void | Promise<void>;
}

export function CloseDialog(props: CloseDialogProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const [pending, setPending] = useState(false);
  const close = usePostApiAttendancePeriodsCodeClose();
  const readiness = useGetApiAttendancePeriodsCodeCloseReadiness(props.code, {
    query: { enabled: props.open },
  });
  const shiftMismatchPendingEmployees = readiness.data?.shiftMismatchPendingEmployees ?? 0;
  const shiftMismatchPendingDays = readiness.data?.shiftMismatchPendingDays ?? 0;

  const noRecordEmployees = readiness.data?.weComNoRecordEmployees ?? 0;

  const confirm = async () => {
    setPending(true);
    try {
      const result = await close.mutateAsync({ code: props.code });
      await props.onDone(result);
      props.onOpenChange(false);
    } catch (error) {
      showError(error);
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
          <AlertDialogTitle>{L("App::WorkbenchClose")}</AlertDialogTitle>
          <AlertDialogDescription>
            {props.employees === 0
              ? L(
                  "App::WorkbenchCloseConfirmAll",
                  props.uncalculatedDays,
                  props.unreviewedEmployees,
                )
              : L(
                  "App::WorkbenchCloseConfirm",
                  props.employees,
                  props.uncalculatedDays,
                  props.unreviewedEmployees,
                )}
            {props.rosterMissing ? (
              <span className="mt-2 block text-destructive">
                {L("App::WorkbenchCloseRosterMissing", props.rosterMissing)}
              </span>
            ) : null}
            {shiftMismatchPendingDays > 0 ? (
              <span className="mt-2 block">
                {L(
                  "App::WorkbenchCloseShiftMismatch",
                  shiftMismatchPendingEmployees,
                  shiftMismatchPendingDays,
                )}
              </span>
            ) : null}
            {noRecordEmployees > 0 ? (
              <span className="mt-2 block">
                {L(
                  "App::WorkbenchCloseWeComNoRecord",
                  noRecordEmployees,
                  readiness.data?.weComNoRecordDays ?? 0,
                )}
              </span>
            ) : null}
          </AlertDialogDescription>
        </AlertDialogHeader>
        <ConfirmFooter
          pending={pending}
          label={L("App::WorkbenchClose")}
          onConfirm={() => void confirm()}
        />
      </AlertDialogContent>
    </AlertDialog>
  );
}

export interface ReopenDialogProps {
  code: string;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onDone: () => void | Promise<void>;
}

export function ReopenDialog(props: ReopenDialogProps) {
  const L = useLocalization();
  const reopen = usePostApiAttendancePeriodsCodeReopen();

  return (
    <ReasonDialog
      open={props.open}
      onOpenChange={props.onOpenChange}
      title={L("App::WorkbenchReopen")}
      fieldId="reopen-reason"
      label={L("App::WorkbenchReopenReason")}
      requiredMessage={L("App::WorkbenchReopenReasonRequired")}
      maxLength={postApiAttendancePeriodsCodeReopenBodyReasonMax}
      confirmLabel={L("App::WorkbenchReopen")}
      submit={async (reason) => {
        await reopen.mutateAsync({ code: props.code, data: { reason } });
        await props.onDone();
      }}
    />
  );
}
