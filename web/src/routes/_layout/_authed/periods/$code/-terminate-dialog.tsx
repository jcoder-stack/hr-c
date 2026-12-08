import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Loader2 } from "lucide-react";
import { useEffect, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceEmployeesQueryKey,
  useGetApiAttendanceEmployeesIdTerminationPreview,
  usePostApiAttendanceEmployeesIdTermination,
} from "@/api/endpoints/employee/employee";
import { getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey } from "@/api/endpoints/period-summary/period-summary";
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

const PREVIEW_DELAY_MS = 500;

export interface TerminateDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  employeeId: string;
  employeeName?: string;
  /** 从周期个人页进来时刷新那一页；员工管理页不带，刷新员工列表 */
  periodCode?: string;
  /** 最后一次有效打卡那天，作为离职日期的默认值；空串表示让 HR 自己选 */
  defaultLeaveDate: string;
}

/**
 * 登记离职日期：一个日期，外加提交前必看的影响面。
 *
 * 这一步会抹掉离职日之后的历史排班，比新建纠正的影响面更大，所以照当日详情抽屉的规矩先干跑：
 * 日期一变就自动拉预览，预览没回来不让提交。
 */
export function TerminateDialog(props: TerminateDialogProps) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const [leaveDate, setLeaveDate] = useState(props.defaultLeaveDate);
  const [invalid, setInvalid] = useState(false);
  // 日历点一下就换一天，直接拿 leaveDate 发请求会在连点翻月时打出一串没人看的预览
  const [debouncedDate, setDebouncedDate] = useState(props.defaultLeaveDate);

  useEffect(() => {
    const timer = setTimeout(() => setDebouncedDate(leaveDate), PREVIEW_DELAY_MS);
    return () => clearTimeout(timer);
  }, [leaveDate]);

  const previewQuery = useGetApiAttendanceEmployeesIdTerminationPreview(
    props.employeeId,
    { leaveDate: debouncedDate },
    { query: { enabled: props.open && debouncedDate !== "" } },
  );
  const terminateMutation = usePostApiAttendanceEmployeesIdTermination();

  // 防抖窗口内屏幕上的日期已经换了，此时的预览是上一天的结果，不能拿它放行提交
  const previewCurrent = debouncedDate === leaveDate && previewQuery.isSuccess;
  const preview = previewCurrent ? previewQuery.data : undefined;
  const pending = terminateMutation.isPending;

  const close = () => {
    if (pending) return;
    props.onOpenChange(false);
  };

  const submit = async () => {
    if (leaveDate === "") {
      setInvalid(true);
      return;
    }
    setInvalid(false);
    try {
      await terminateMutation.mutateAsync({
        id: props.employeeId,
        data: { leaveDate },
      });
      toast.success(L("App::TerminationQueued"));
      await queryClient.invalidateQueries({
        queryKey: props.periodCode
          ? getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey(props.periodCode, props.employeeId)
          : getGetApiAttendanceEmployeesQueryKey(),
      });
      props.onOpenChange(false);
    } catch (error) {
      showError(error);
    }
  };

  const closedPeriods = (preview?.closedPeriodCodes ?? []).join("、");

  return (
    <Dialog open={props.open} onOpenChange={(open) => (open ? undefined : close())}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>{L("App::RegisterLeaveDate")}</DialogTitle>
          <DialogDescription>
            {props.employeeName ? `${props.employeeName} · ` : ""}
            {L("App::RegisterLeaveDateHint")}
          </DialogDescription>
        </DialogHeader>

        <form
          className="space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            void submit();
          }}
        >
          {invalid ? <FormErrorSummary errors={[L("App::LeaveDateRequired")]} /> : null}
          {previewQuery.isError ? <FormErrorSummary errors={[L("Crud:OperationFailed")]} /> : null}

          <div className="space-y-2">
            <Label htmlFor="terminate-leave-date">{L("App::EmployeeLeaveDate")}</Label>
            <DatePicker
              id="terminate-leave-date"
              aria-required
              aria-invalid={invalid}
              value={parseIso(leaveDate, ISO_DATE)}
              onChange={(date) => {
                setLeaveDate(formatIso(date, ISO_DATE));
                setInvalid(false);
              }}
            />
          </div>

          <div className="space-y-1 rounded-lg border border-border bg-card p-3 text-sm">
            <p className="text-xs text-muted-foreground">{L("App::TerminationPreview")}</p>
            {preview ? (
              <>
                <p className="tabular-nums">
                  {L("App::TerminationSchedulesRemoved", preview.schedulesRemoved ?? 0)}
                </p>
                <p className="tabular-nums">
                  {L("App::TerminationAbsentCleared", preview.absentDaysCleared ?? 0)}
                </p>
                {/* 封账周期一天都不会改，不写出来 HR 会以为登记完这几个月的账也干净了 */}
                {(preview.closedDays ?? 0) > 0 ? (
                  <p className="tabular-nums text-muted-foreground">
                    {L("App::TerminationClosedUnchanged", preview.closedDays ?? 0, closedPeriods)}
                  </p>
                ) : null}
              </>
            ) : leaveDate === "" ? (
              <p className="text-muted-foreground">{L("App::LeaveDateRequired")}</p>
            ) : (
              <p className="flex items-center gap-2 text-muted-foreground">
                <Loader2 width={14} height={14} className="animate-spin" />
                {L("App::TerminationPreviewLoading")}
              </p>
            )}
          </div>

          <DialogFooter>
            <Button type="button" variant="ghost" disabled={pending} onClick={close}>
              {L("Form:Cancel")}
            </Button>
            <Button type="submit" disabled={pending || !preview}>
              {pending ? <Loader2 width={14} height={14} className="animate-spin" /> : null}
              {L("App::RegisterLeaveDate")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
