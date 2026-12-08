import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Loader2 } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceEmployeesQueryKey,
  usePutApiAttendanceEmployeesIdPayType,
} from "@/api/endpoints/employee/employee";
import type { JcStackAttendanceDirectoryEmployeeDto, JcStackAttendanceDirectoryPayType } from "@/api/models";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { Button } from "@/components/ui/button";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { cn } from "@/lib/utils";
import {
  PAY_TYPE_UNMARKED,
  PAY_TYPE_KEYS,
  payTypeToSelectValue,
  selectValueToPayType,
} from "./-employee-form";

const PAY_TYPE_OPTIONS = ["0", "1", "2", "3", PAY_TYPE_UNMARKED];

export interface PayTypeDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  employee: JcStackAttendanceDirectoryEmployeeDto;
  onSaved: (employee: JcStackAttendanceDirectoryEmployeeDto) => void;
}

/** 调整计薪方式：人工改动覆盖现值，下次导入花名册时再按花名册覆盖；选「未标记」即清空。 */
export function PayTypeDialog(props: PayTypeDialogProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const initial = payTypeToSelectValue(props.employee.payType);
  const [value, setValue] = useState(initial);
  const mutation = usePutApiAttendanceEmployeesIdPayType();
  const pending = mutation.isPending;

  const close = () => {
    if (pending) return;
    props.onOpenChange(false);
  };

  const submit = async () => {
    try {
      // 未标记时不带字段，后端按缺省的 null 清空（生成类型不含 null）。
      const updated = await mutation.mutateAsync({
        id: props.employee.id ?? "",
        data: { payType: (selectValueToPayType(value) ?? undefined) as JcStackAttendanceDirectoryPayType | undefined },
      });
      toast.success(L("App::PayTypeSaved"));
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceEmployeesQueryKey() });
      props.onSaved(updated);
      props.onOpenChange(false);
    } catch (error) {
      showError(error);
    }
  };

  return (
    <Dialog open={props.open} onOpenChange={(open) => (open ? undefined : close())}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>{L("App::AdjustPayTypeTitle")}</DialogTitle>
          <DialogDescription>{props.employee.name ?? ""}</DialogDescription>
        </DialogHeader>

        <form
          className="space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            void submit();
          }}
        >
          {/* 选项只有五个：单选列表一眼看全、整行可点，下拉要先点开才知道有什么 */}
          <fieldset className="space-y-2">
            <legend className="sr-only">{L("App::EmployeePayType")}</legend>
            {PAY_TYPE_OPTIONS.map((option) => {
              const checked = value === option;
              return (
                <label
                  key={option}
                  className={cn(
                    "flex min-h-11 cursor-pointer items-center gap-3 rounded-lg border px-3 py-2 text-sm has-focus-visible:ring-2 has-focus-visible:ring-ring",
                    checked ? "border-primary bg-accent" : "hover:bg-muted",
                  )}
                >
                  <input
                    type="radio"
                    name="pay-type"
                    value={option}
                    checked={checked}
                    onChange={() => setValue(option)}
                    className="size-4 accent-primary"
                  />
                  <span className="font-medium">
                    {L(option === PAY_TYPE_UNMARKED ? "App::PayTypeUnmarked" : PAY_TYPE_KEYS[Number(option)])}
                  </span>
                  {option === initial ? (
                    <span className="ml-auto text-sm text-muted-foreground">{L("App::PayTypeCurrent")}</span>
                  ) : null}
                </label>
              );
            })}
          </fieldset>
          <p className="rounded-lg bg-muted px-3 py-2 text-sm">{L("App::PayTypeAdjustHint")}</p>

          <DialogFooter>
            <Button type="button" variant="ghost" disabled={pending} onClick={close}>
              {L("Form:Cancel")}
            </Button>
            <Button type="submit" disabled={pending}>
              {pending ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
              {L("Form:Save")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
