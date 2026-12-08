import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Loader2 } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceEmployeesQueryKey,
  usePostApiAttendanceEmployeesIdRehire,
} from "@/api/endpoints/employee/employee";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { formatIso, ISO_DATE, parseIso } from "@/components/date-picker/date-io";
import { DatePicker } from "@/components/date-picker/date-picker";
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

export interface RehireDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  employeeId: string;
  employeeName?: string;
  leaveDate?: string;
}

/** 登记返聘：新开一段任职、之前的段保留；是否晚于离职日期由后端判定，这里只把离职日期摆出来让 HR 对照。 */
export function RehireDialog(props: RehireDialogProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const [hireDate, setHireDate] = useState("");
  const [invalid, setInvalid] = useState(false);
  const rehireMutation = usePostApiAttendanceEmployeesIdRehire();
  const pending = rehireMutation.isPending;

  const close = () => {
    if (pending) return;
    props.onOpenChange(false);
  };

  const submit = async () => {
    if (hireDate === "") {
      setInvalid(true);
      return;
    }
    setInvalid(false);
    try {
      await rehireMutation.mutateAsync({ id: props.employeeId, data: { hireDate } });
      toast.success(L("App::RehireQueued"));
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceEmployeesQueryKey() });
      props.onOpenChange(false);
    } catch (error) {
      showError(error);
    }
  };

  return (
    <Dialog open={props.open} onOpenChange={(open) => (open ? undefined : close())}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>{L("App::RegisterRehire")}</DialogTitle>
          <DialogDescription>
            {props.employeeName ? `${props.employeeName} · ` : ""}
            {L("App::RehireKeepsSpans")}
          </DialogDescription>
        </DialogHeader>

        <form
          className="space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            void submit();
          }}
        >
          {invalid ? <FormErrorSummary errors={[L("App::RehireDateRequired")]} /> : null}

          {/* 返聘日期必须晚于它，是 HR 要对照的数字，单独摆出来而不是夹在说明句里 */}
          <div className="flex items-center justify-between gap-3 rounded-lg bg-muted px-3 py-2">
            <span className="text-sm text-muted-foreground">{L("App::RehireLastLeaveDate")}</span>
            <span className="text-base font-medium tabular-nums">{props.leaveDate || "—"}</span>
          </div>

          <div className="space-y-2">
            <Label htmlFor="rehire-date">{L("App::RehireDate")}</Label>
            <DatePicker
              id="rehire-date"
              aria-required
              aria-invalid={invalid}
              value={parseIso(hireDate, ISO_DATE)}
              onChange={(date) => {
                setHireDate(formatIso(date, ISO_DATE));
                setInvalid(false);
              }}
            />
            {props.leaveDate ? (
              <p className="text-sm text-muted-foreground">{L("App::RehireMustBeAfter", props.leaveDate)}</p>
            ) : null}
          </div>

          <DialogFooter>
            <Button type="button" variant="ghost" disabled={pending} onClick={close}>
              {L("Form:Cancel")}
            </Button>
            <Button type="submit" disabled={pending}>
              {pending ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
              {L("App::RegisterRehire")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
