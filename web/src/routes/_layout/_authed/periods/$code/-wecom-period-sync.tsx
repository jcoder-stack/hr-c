import { PermissionGuard, useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { ChevronRight, Loader2, RefreshCw } from "lucide-react";
import { type ReactNode, useEffect, useRef, useState } from "react";
import { toast } from "sonner";
import { useGetApiAttendanceRecalculationRunsId } from "@/api/endpoints/recalculation/recalculation";
import { useGetApiAttendancePeriodsCodeWecomNoRecordsSummary } from "@/api/endpoints/we-com-no-record/we-com-no-record";
import {
  getGetApiAttendanceWecomSyncPeriodsCodeStateQueryKey,
  useGetApiAttendanceWecomSyncPeriodsCodeState,
  usePostApiAttendanceWecomSyncPeriodsCode,
} from "@/api/endpoints/we-com-period-sync/we-com-period-sync";
import type {
  JcStackAttendanceSyncWeComPeriodSyncGroupDto as SyncGroupDto,
  JcStackAttendanceSyncWeComPeriodSyncItemDto as SyncItemDto,
  JcStackAttendanceSyncWeComPeriodSyncRunDto as SyncRunDto,
} from "@/api/models";
import { abpErrorMessage } from "@/components/abp/crud/abp-form-errors";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant } from "@/components/attendance/time";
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
import { Button } from "@/components/ui/button";
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { AttendancePermissions } from "@/permissions";
import { shouldKeepPolling } from "@/routes/_layout/_authed/periods/-workbench";
import { isAttendanceQuery } from "@/routes/_layout/_authed/periods/$code/-follow-recalculation";
import {
  syncGroupCountKey,
  syncGroupHintKey,
  syncGroupTarget,
  syncGroupTitleKey,
  syncToHandle,
} from "@/routes/_layout/_authed/periods/$code/-wecom-sync-result";
import {
  RUN_STATUS,
  SYNC_TRIGGER,
  justFinished,
  periodSyncView,
  runJustFinished,
} from "@/routes/_layout/_authed/periods/$code/-wecom-period-sync-state";

const POLL_INTERVAL_MS = 3_000;

interface WeComPeriodSyncProps {
  code: string;
  /** 工作台上正在跑或刚跑过的重算。 */
  recalculationRunId: string | null;
  /** 重算落到终态或查不到状态时，刷新工作台的最近重算与企微无记录。 */
  onRecalculationSettled: () => Promise<void>;
}

/** 周期工作台上的「全量同步企微」按钮与最近一次结果。只有 `Sync.Run` 的人看得到，没有权限也不请求状态。 */
export function WeComPeriodSync(props: WeComPeriodSyncProps) {
  return (
    <PermissionGuard policy={AttendancePermissions.Sync.Run}>
      <PeriodSync {...props} />
    </PermissionGuard>
  );
}

function PeriodSync({ code, recalculationRunId, onRecalculationSettled }: WeComPeriodSyncProps) {
  const L = useLocalization();
  const queryClient = useQueryClient();
  const showError = useBackendErrorToast();
  const timeZone = useTenantTimeZone();
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [resultOpen, setResultOpen] = useState(false);

  const stateQuery = useGetApiAttendanceWecomSyncPeriodsCodeState(code, {
    query: {
      refetchInterval: (query) => (query.state.data?.active ? POLL_INTERVAL_MS : false),
    },
  });
  const sync = usePostApiAttendanceWecomSyncPeriodsCode();
  const state = stateQuery.data;
  const view = periodSyncView(state);
  const lastRun = state?.lastRun;

  const previous = useRef<typeof state>(undefined);
  useEffect(() => {
    if (!state) return;
    if (justFinished(previous.current, state)) {
      void queryClient.invalidateQueries({ predicate: isAttendanceQuery });
    }
    if (runJustFinished(previous.current, state)) {
      const run = state.lastRun;
      if (run?.status === RUN_STATUS.Failed) {
        toast.error(run.failureReason || L("App::WeComPeriodSyncFailed"));
      } else if (run?.status === RUN_STATUS.PartiallySucceeded) {
        toast.warning(L("App::WeComPeriodSyncDonePartial"));
      } else {
        toast.success(
          L("App::WeComPeriodSyncDone", String(run?.coveredEmployees ?? 0), String(run?.punchesCreated ?? 0)),
        );
      }
    }
    previous.current = state;
  }, [state, queryClient, L]);

  const start = async () => {
    try {
      const next = await sync.mutateAsync({ code });
      queryClient.setQueryData(getGetApiAttendanceWecomSyncPeriodsCodeStateQueryKey(code), next);
      setConfirmOpen(false);
      toast.info(L("App::WeComPeriodSyncStarted"));
    } catch (error) {
      setConfirmOpen(false);
      showError(error);
    }
  };

  const reason = view.reasonKey
    ? L(view.reasonKey)
    : stateQuery.isError
      ? (abpErrorMessage(stateQuery.error) ?? L("Crud:OperationFailed"))
      : null;
  const disabled = view.buttonDisabled || stateQuery.isError || sync.isPending;
  const busy = view.polling || sync.isPending;

  const button = (
    <Button type="button" variant="outline" disabled={disabled} onClick={() => setConfirmOpen(true)}>
      {busy ? (
        <Loader2 width={14} height={14} className="animate-spin" />
      ) : (
        <RefreshCw width={14} height={14} />
      )}
      {L(busy ? "App::WeComPeriodSyncRunning" : "App::WeComPeriodSyncRun")}
    </Button>
  );

  const lastRunText = lastRun ? runSummary(L, lastRun, timeZone) : null;
  // 自动跑的要标出来：失败时 HR 没点过按钮，不标会不知道这条从哪来
  const summary =
    lastRunText && lastRun?.trigger === SYNC_TRIGGER.Scheduled
      ? L("App::WeComPeriodSyncAutoPrefix", lastRunText)
      : lastRunText;
  return (
    <>
      {reason === null ? (
        button
      ) : (
        // 禁用的按钮收不到 hover，提示挂在外层 span 上
        <Tooltip>
          <TooltipTrigger asChild>
            <span tabIndex={disabled ? 0 : undefined} className="inline-flex">
              {button}
            </span>
          </TooltipTrigger>
          <TooltipContent className="max-w-80">{reason}</TooltipContent>
        </Tooltip>
      )}
      {summary ? (
        <button
          type="button"
          className="basis-full text-left text-xs text-muted-foreground underline-offset-4 hover:underline"
          onClick={() => setResultOpen(true)}
        >
          {summary}
        </button>
      ) : null}

      <AlertDialog
        open={confirmOpen}
        onOpenChange={(open) => (open || sync.isPending ? undefined : setConfirmOpen(false))}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{L("App::WeComPeriodSyncConfirmTitle")}</AlertDialogTitle>
            <AlertDialogDescription>
              {L(
                "App::WeComPeriodSyncConfirm",
                state?.from ?? "",
                state?.to ?? "",
                state?.approvalFrom ?? "",
                state?.approvalTo ?? "",
                code,
              )}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={sync.isPending}>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              disabled={sync.isPending}
              onClick={(event) => {
                // 默认点击会在请求发出前关掉对话框
                event.preventDefault();
                void start();
              }}
            >
              {sync.isPending ? <Loader2 className="animate-spin" /> : null}
              {L("App::WeComPeriodSyncConfirmAction")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>

      {lastRun ? (
        <Dialog open={resultOpen} onOpenChange={setResultOpen}>
          <DialogContent className="flex max-h-[85vh] flex-col gap-4 sm:max-w-2xl">
            <SyncResult
              code={code}
              run={lastRun}
              recalculationRunId={recalculationRunId}
              onRecalculationSettled={onRecalculationSettled}
            />
          </DialogContent>
        </Dialog>
      ) : null}
    </>
  );
}

function runSummary(L: ReturnType<typeof useLocalization>, run: SyncRunDto, timeZone: string): string {
  const started = formatInstant(run.startedAtUtc, timeZone);
  if (run.status === RUN_STATUS.Queued || run.status === RUN_STATUS.Running) {
    return L("App::WeComPeriodSyncLastRunActive", started);
  }
  const at = formatInstant(run.finishedAtUtc ?? run.startedAtUtc, timeZone);
  if (run.status === RUN_STATUS.Failed) {
    return L("App::WeComPeriodSyncLastRunFailed", at, run.failureReason ?? "");
  }
  return L("App::WeComPeriodSyncLastRun", at, String(run.coveredEmployees ?? 0));
}

/** 只在弹窗打开时挂载，企微无记录的人数与重算状态也就只在打开时查。 */
function SyncResult({
  code,
  run,
  recalculationRunId,
  onRecalculationSettled,
}: WeComPeriodSyncProps & { run: SyncRunDto }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const seesNoRecord = usePermissionChecker()(AttendancePermissions.Calculation.Default);
  const summaryQuery = useGetApiAttendancePeriodsCodeWecomNoRecordsSummary(code, {
    query: { enabled: seesNoRecord, refetchOnMount: "always" },
  });
  const recalculation = useGetApiAttendanceRecalculationRunsId(recalculationRunId ?? "", {
    query: {
      enabled: seesNoRecord && recalculationRunId !== null,
      refetchInterval: (query) =>
        query.state.status === "error" || !shouldKeepPolling(query.state.data?.status) ? false : POLL_INTERVAL_MS,
    },
  });
  const recalculating =
    !recalculation.isError && recalculation.data !== undefined && shouldKeepPolling(recalculation.data.status);

  const wasRecalculating = useRef(false);
  useEffect(() => {
    if (wasRecalculating.current && !recalculating) void onRecalculationSettled();
    wasRecalculating.current = recalculating;
  }, [recalculating, onRecalculationSettled]);

  const noRecord = seesNoRecord ? summaryQuery.data : undefined;
  const toHandle = syncToHandle(run.toHandle ?? [], noRecord);
  const informational = run.informational ?? [];
  const at = formatInstant(run.finishedAtUtc ?? run.startedAtUtc, timeZone);
  const stats: [string, string][] = [
    ["App::WeComPeriodSyncCovered", String(run.coveredEmployees ?? 0)],
    ["App::WeComPeriodSyncMembersRoster", `${run.members ?? 0} / ${run.rosterActiveEmployees ?? 0}`],
    ["App::WeComPeriodSyncPunches", String(run.punchesCreated ?? 0)],
    [
      "App::WeComPeriodSyncApprovals",
      `${run.approvalsCreated ?? 0} · ${run.approvalsUpdated ?? 0} · ${run.approvalsRevoked ?? 0}`,
    ],
  ];
  return (
    <>
      <DialogHeader>
        <div className="flex flex-wrap items-center gap-2 pr-6">
          <DialogTitle>{L("App::WeComPeriodSyncResultTitle")}</DialogTitle>
          {toHandle.length > 0 ? (
            <StatusBadge status="warning">{L("App::WeComPeriodSyncToHandleCount", toHandle.length)}</StatusBadge>
          ) : null}
          <span className="text-xs text-muted-foreground tabular-nums sm:ml-auto">
            {run.trigger === SYNC_TRIGGER.Scheduled ? L("App::WeComPeriodSyncAutoPrefix", at) : at}
          </span>
        </div>
      </DialogHeader>
      <div className="min-h-0 flex-1 space-y-4 overflow-y-auto text-sm">
        {run.failureReason ? (
          <p className="break-words text-destructive">
            {L("App::WeComPeriodSyncFailureReason")}: {run.failureReason}
          </p>
        ) : null}
        <dl className="grid grid-cols-2 gap-2 sm:grid-cols-4">
          {stats.map(([key, value]) => (
            <div key={key} className="rounded-md bg-muted px-3 py-2">
              <dt className="text-xs text-muted-foreground">{L(key)}</dt>
              <dd className="text-lg tabular-nums">{value}</dd>
            </div>
          ))}
        </dl>
        {seesNoRecord && summaryQuery.isError && !noRecord ? (
          <p className="text-xs text-destructive">{L("App::WeComPeriodSyncNoRecordFailed")}</p>
        ) : null}
        <ResultSection title={L("App::WeComPeriodSyncToHandle")} visible={toHandle.length > 0}>
          {toHandle.map((group, index) =>
            group === "noRecord" ? (
              <ResultGroup
                key="noRecord"
                title={L("App::WeComNoRecord:Title")}
                count={L("App::ScheduleAnomaly:People", noRecord?.people ?? 0)}
                hint={L("App::WeComPeriodSyncNoRecordHint", noRecord?.days ?? 0)}
                note={recalculating ? L("App::WeComPeriodSyncRecalculating") : undefined}
                warning
                defaultOpen
              >
                <Button asChild size="sm">
                  <Link to="/periods/$code/wecom-no-record" params={{ code }}>
                    {L("App::WeComPeriodSyncNoRecordLink")}
                  </Link>
                </Button>
              </ResultGroup>
            ) : (
              <SyncGroup key={group.type ?? `unknown-${index}`} group={group} warning />
            ),
          )}
        </ResultSection>
        <ResultSection title={L("App::WeComPeriodSyncInformational")} visible={informational.length > 0}>
          {informational.map((group, index) => (
            <SyncGroup key={group.type ?? `unknown-${index}`} group={group} />
          ))}
        </ResultSection>
        <DialogDescription className="text-xs">{L("App::WeComPeriodSyncExcelHint")}</DialogDescription>
      </div>
    </>
  );
}

function ResultSection(props: { title: string; visible: boolean; children: ReactNode }) {
  if (!props.visible) return null;
  return (
    <section className="space-y-2">
      <h3 className="font-medium">{props.title}</h3>
      {props.children}
    </section>
  );
}

function ResultGroup(props: {
  title: string;
  count: string;
  hint?: string;
  note?: string;
  /** 要处理的类用提醒色；仅供查看的用中性色。 */
  warning?: boolean;
  defaultOpen?: boolean;
  children: ReactNode;
}) {
  return (
    <Collapsible defaultOpen={props.defaultOpen} className="rounded-md border border-border">
      <CollapsibleTrigger className="group flex w-full items-start gap-2 rounded-md px-3 py-2 text-left focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none">
        <ChevronRight
          width={16}
          height={16}
          aria-hidden
          className="mt-0.5 shrink-0 transition-transform group-data-[state=open]:rotate-90"
        />
        <span className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-1">
          <span className="font-medium">{props.title}</span>
          <StatusBadge status={props.warning ? "warning" : "neutral"} className="tabular-nums">
            {props.count}
          </StatusBadge>
          {props.hint ? <span className="text-xs text-muted-foreground">{props.hint}</span> : null}
          {props.note ? <span className="text-xs text-status-warning">{props.note}</span> : null}
        </span>
      </CollapsibleTrigger>
      <CollapsibleContent className="space-y-2 px-3 pb-3">{props.children}</CollapsibleContent>
    </Collapsible>
  );
}

function SyncGroup({ group, warning }: { group: SyncGroupDto; warning?: boolean }) {
  const L = useLocalization();
  const items = group.items ?? [];
  const hintKey = syncGroupHintKey(group.type);
  const target = syncGroupTarget(group.type);
  return (
    <ResultGroup
      title={L(syncGroupTitleKey(group.type))}
      count={L(syncGroupCountKey(group.type), items.length)}
      hint={hintKey ? L(hintKey) : undefined}
      warning={warning}
    >
      <ItemList items={items} />
      {target ? (
        <PermissionGuard policy={target.policy}>
          <Button asChild variant="outline" size="sm">
            <Link to={target.to}>{L(target.label)}</Link>
          </Button>
        </PermissionGuard>
      ) : null}
    </ResultGroup>
  );
}

/** 完整结果集，不分页；长列表在对话框内部滚动。 */
function ItemList(props: { items: SyncItemDto[] }) {
  const L = useLocalization();
  return (
    <ul className="max-h-56 divide-y divide-border overflow-y-auto rounded-md border border-border">
      {props.items.map((item, index) => (
        // 账号可能为空或重复，序号只在这份静态列表里充当 key
        // biome-ignore lint/suspicious/noArrayIndexKey: static complete list
        <li key={index} className="flex flex-col gap-0.5 px-3 py-2 sm:flex-row sm:gap-3">
          <span className="shrink-0 font-mono text-xs sm:w-32 sm:break-all">
            {item.account || L("App::WeComPeriodSyncNoAccount")}
          </span>
          <span className="min-w-0 break-words text-muted-foreground">{item.message}</span>
        </li>
      ))}
    </ul>
  );
}
