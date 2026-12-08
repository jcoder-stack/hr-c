import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { format, parseISO } from "date-fns";
import { Loader2, RefreshCw } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";
import {
  postApiAttendanceWecomSyncEmployeesEmployeeIdPeriodsCode,
  useGetApiAttendanceWecomSyncEmployeesEmployeeIdPeriodsCodeState,
} from "@/api/endpoints/we-com-employee-sync/we-com-employee-sync";
import {
  getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey,
  getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryOptions,
} from "@/api/endpoints/period-summary/period-summary";
import type { JcStackAttendanceSettlementEmployeePeriodViewDto as PeriodViewDto } from "@/api/models";
import { abpErrorMessage } from "@/components/abp/crud/abp-form-errors";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { type DateRange, DateRangePicker } from "@/components/date-picker/date-range-picker";
import { Button } from "@/components/ui/button";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { AttendancePermissions } from "@/permissions";
import {
  isAttendanceQuery,
  recalculationLanded,
  waitForQuery,
} from "@/routes/_layout/_authed/periods/$code/-follow-recalculation";

/** 照后端 EmployeeSyncBlock 的取值；生成的枚举成员名是 NUMBER_0/1/2，读不出语义。 */
export const SYNC_BLOCK = {
  None: 0,
  NotConfigured: 1,
  NotBound: 2,
  Left: 3,
  PeriodClosed: 4,
  BeforeSyncFrom: 5,
  PeriodNotStarted: 6,
} as const;

const BLOCK_MESSAGE_KEYS: Record<number, string> = {
  [SYNC_BLOCK.NotConfigured]: "App::WeComSyncBlock:NotConfigured",
  [SYNC_BLOCK.NotBound]: "App::WeComSyncBlock:NotBound",
  [SYNC_BLOCK.Left]: "App::WeComSyncBlock:Left",
  [SYNC_BLOCK.PeriodClosed]: "App::WeComSyncBlock:PeriodClosed",
  [SYNC_BLOCK.BeforeSyncFrom]: "App::WeComSyncBlock:BeforeSyncFrom",
  [SYNC_BLOCK.PeriodNotStarted]: "App::WeComSyncBlock:PeriodNotStarted",
};

/** 按钮被挡时的原因词条键；可同步返回 null。 */
export function syncBlockMessage(block: number | undefined): string | null {
  return block === undefined ? null : (BLOCK_MESSAGE_KEYS[block] ?? null);
}

/**
 * 选中的日子要整段落在可同步范围内才放行；后端同样会拒绝，这里先挡住，省得 HR 点了才看到报错。
 * 起止没选全、或有一端超出范围，都返回 null。
 */
export function chosenSyncRange(range: DateRange | undefined, from: string, to: string) {
  if (!range?.from || !range.to || !from || !to) return null;
  const chosen = { from: format(range.from, "yyyy-MM-dd"), to: format(range.to, "yyyy-MM-dd") };
  return chosen.from >= from && chosen.to <= to && chosen.from <= chosen.to ? chosen : null;
}

/** 个人日历上的「同步企微数据」：只同步这个人，默认整个可同步范围，也可以只选其中几天；请求内完成。只有 `Sync.Run` 的人看得到。 */
export function WeComSyncButton(props: { code: string; employeeId: string }) {
  return (
    <PermissionGuard policy={AttendancePermissions.Sync.Run}>
      <SyncButton {...props} />
    </PermissionGuard>
  );
}

function SyncButton({ code, employeeId }: { code: string; employeeId: string }) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const showError = useBackendErrorToast();
  const stateQuery = useGetApiAttendanceWecomSyncEmployeesEmployeeIdPeriodsCodeState(employeeId, code);
  const state = stateQuery.data;
  const from = state?.from ?? "";
  const to = state?.to ?? "";

  const [picking, setPicking] = useState(false);
  const [picked, setPicked] = useState<DateRange | undefined>();
  const chosen = chosenSyncRange(picked, from, to);

  const sync = useMutation({
    // 不带日期即整个可同步范围；带了就只拉取、只重算那几天
    mutationFn: (days: { from: string; to: string } | undefined) =>
      postApiAttendanceWecomSyncEmployeesEmployeeIdPeriodsCode(employeeId, code, days),
    // 基线必须在写之前取：重算可能赶在接口返回前就跑完
    onMutate: () => ({
      before:
        queryClient.getQueryData<PeriodViewDto>(
          getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey(code, employeeId),
        )?.days ?? [],
    }),
    onError: showError,
    // 挂在 useMutation 上而不是 mutate 的回调：关抽屉、换页面后也要跟到重算结束
    onSuccess: (result, days, context) => {
      toast.success(
        L(
          "App::WeComSyncDone",
          String(result.punchesCreated ?? 0),
          String(result.approvalsCreated ?? 0),
          String(result.approvalsUpdated ?? 0),
          String(result.approvalsRevoked ?? 0),
        ),
      );
      const notices = result.notices ?? [];
      for (const notice of notices) toast.info(notice);
      void queryClient.invalidateQueries({ predicate: isAttendanceQuery });
      if (!result.recalculationStarted) {
        if (notices.length === 0) toast.warning(L("App::WeComSyncNoRecalc"));
        return;
      }
      // 人工核算员工没有日行，重算落地没有可比较的信号：不挂「重算中」，也不会误报「重算较慢」
      if (context.before.length === 0) return;
      const toastId = toast.loading(L("App::WeComSyncRecalculating"));
      void waitForQuery<PeriodViewDto>(
        queryClient,
        getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryOptions(code, employeeId),
        (view) => recalculationLanded(context.before, view.days ?? [], days?.from ?? from, days?.to ?? to),
      ).then(async (landed) => {
        if (landed) toast.success(L("App::RecalculationDone"), { id: toastId });
        else toast.info(L("App::RecalculationSlow"), { id: toastId });
        await queryClient.invalidateQueries({ predicate: isAttendanceQuery });
      });
    },
  });

  const blockKey = syncBlockMessage(state?.block);
  const reason = blockKey
    ? L(blockKey)
    : stateQuery.isError
      ? (abpErrorMessage(stateQuery.error) ?? L("Crud:OperationFailed"))
      : null;
  const disabled = sync.isPending || stateQuery.isPending || blockKey !== null || stateQuery.isError;

  const icon = sync.isPending ? (
    <Loader2 width={14} height={14} className="animate-spin" />
  ) : (
    <RefreshCw width={14} height={14} />
  );
  const label = L(sync.isPending ? "App::WeComSyncRunning" : "App::WeComSyncRun");
  const pending = state?.recalculationPending === true && blockKey === null;
  // 选了日期却没选全或超出范围时不放行；一天都没选就是整个可同步范围
  const invalidPick = picked?.from !== undefined && chosen === null;
  const button = disabled ? (
    <Button type="button" variant="outline" size="sm" disabled>
      {icon}
      {label}
    </Button>
  ) : (
    <Popover open={picking} onOpenChange={setPicking}>
      <PopoverTrigger asChild>
        <Button type="button" variant="outline" size="sm">
          {icon}
          {label}
        </Button>
      </PopoverTrigger>
      <PopoverContent align="end" className="w-80 space-y-3">
        <p className="text-sm text-muted-foreground">{L("App::WeComSyncPickDaysHint", from, to)}</p>
        <DateRangePicker
          value={picked}
          onChange={setPicked}
          placeholder={L("App::WeComSyncWholeRange", from, to)}
          min={from ? parseISO(from) : undefined}
          max={to ? parseISO(to) : undefined}
        />
        {invalidPick && picked?.to ? (
          <p className="text-sm text-destructive">{L("App::WeComSyncPickDaysOutside", from, to)}</p>
        ) : null}
        <div className="flex items-center justify-between gap-2">
          {picked?.from ? (
            <Button type="button" variant="ghost" size="sm" onClick={() => setPicked(undefined)}>
              {L("App::WeComSyncPickDaysClear")}
            </Button>
          ) : (
            <span />
          )}
          <Button
            type="button"
            size="sm"
            disabled={invalidPick}
            onClick={() => {
              setPicking(false);
              sync.mutate(chosen ?? undefined);
            }}
          >
            {L(chosen ? "App::WeComSyncPickDaysRun" : "App::WeComSyncWholeRun")}
          </Button>
        </div>
      </PopoverContent>
    </Popover>
  );
  const mainControl =
    reason === null ? (
      button
    ) : (
      // 禁用的按钮收不到 hover，提示挂在外层 span 上
      <Tooltip>
        <TooltipTrigger asChild>
          <span tabIndex={0} className="inline-flex">
            {button}
          </span>
        </TooltipTrigger>
        <TooltipContent className="max-w-80">{reason}</TooltipContent>
      </Tooltip>
    );
  if (!pending) return mainControl;
  return (
    <span className="inline-flex items-center gap-2">
      {mainControl}
      <span className="text-xs text-muted-foreground">{L("App::WeComSyncRecalcPending")}</span>
    </span>
  );
}
