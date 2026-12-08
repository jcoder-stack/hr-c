import { useLocalization } from "@jcoder-stack/abp-react/react";
import { Loader2 } from "lucide-react";
import { type ReactNode, useState } from "react";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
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

export interface ReasonDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  title: string;
  description?: ReactNode;
  /** 同一页面可能同时挂多个原因对话框，label 与 textarea 的关联要靠调用方给的唯一 id。 */
  fieldId: string;
  label: string;
  requiredMessage: string;
  maxLength: number;
  confirmLabel: string;
  submit: (reason: string) => Promise<void>;
}

/** 「填一条原因再确认」的对话框：重开周期与放弃重算共用，前端只拦空原因，
 *  长度与其余口径由后端兜底。 */
export function ReasonDialog(props: ReasonDialogProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const [reason, setReason] = useState("");
  const [invalid, setInvalid] = useState(false);
  const [pending, setPending] = useState(false);

  const close = () => {
    setReason("");
    setInvalid(false);
    props.onOpenChange(false);
  };

  const submit = async () => {
    const trimmed = reason.trim();
    if (trimmed === "") {
      setInvalid(true);
      return;
    }
    setInvalid(false);
    setPending(true);
    try {
      await props.submit(trimmed);
      close();
    } catch (error) {
      showError(error);
    } finally {
      setPending(false);
    }
  };

  return (
    <Dialog
      open={props.open}
      onOpenChange={(open) => {
        if (!open && !pending) close();
      }}
    >
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>{props.title}</DialogTitle>
          {props.description ? <DialogDescription>{props.description}</DialogDescription> : null}
        </DialogHeader>

        <form
          className="space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            void submit();
          }}
        >
          {invalid ? <FormErrorSummary errors={[props.requiredMessage]} /> : null}

          <div className="space-y-2">
            <Label htmlFor={props.fieldId}>{props.label}</Label>
            <Textarea
              id={props.fieldId}
              value={reason}
              aria-invalid={invalid}
              maxLength={props.maxLength}
              onChange={(event) => {
                setReason(event.target.value);
                setInvalid(false);
              }}
            />
          </div>

          <DialogFooter>
            <Button type="button" variant="ghost" disabled={pending} onClick={close}>
              {L("Form:Cancel")}
            </Button>
            <Button type="submit" disabled={pending}>
              {pending && <Loader2 className="animate-spin" />}
              {props.confirmLabel}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
