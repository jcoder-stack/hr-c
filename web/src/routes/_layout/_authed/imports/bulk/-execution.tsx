import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { Link } from "@tanstack/react-router";
import { Check, Minus, X } from "lucide-react";
import { useState } from "react";
import {
  getPostApiAttendanceBulkImportsIdDiscardMutationOptions,
  usePostApiAttendanceBulkImportsIdDiscard,
} from "@/api/endpoints/bulk-import/bulk-import";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { Instant } from "@/components/attendance/tenant-time-zone";
import { formatPeriod } from "@/components/attendance/time";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { AttendancePermissions } from "@/permissions";
import { RecalculationProgress } from "@/routes/_layout/_authed/periods/$code/-recalculate";
import {
  BULK_SOURCE_KEYS,
  BULK_STATUS,
  BULK_STATUS_KEYS,
  BULK_STATUS_TONE,
  type BulkItem,
  type BulkTask,
  bulkTaskScope,
  itemCountsShown,
  itemOutcomeKey,
  periodPendingKey,
  PERIOD_SKIP_NOT_SELECTED,
  periodSkipKeys,
  previewRows,
  type StepState,
  stepProgress,
  stepStates,
} from "@/routes/_layout/_authed/imports/-bulk-imports";
import {
  ConfirmDialog,
  KindText,
  TableFrame,
  useBulkTaskFailure,
  useMutationInFlight,
  useWriteBulkTask,
  WarningAlert,
} from "@/routes/_layout/_authed/imports/bulk/-bulk-task";

const PERIOD_SKIP_FILE_FAILED = 3;
const PERIOD_SKIP_START_FAILED = 5;
const OUTCOME_IMPORTED = 1;
const OUTCOME_FAILED = 2;

function Step(props: { label: string; state: StepState }) {
  const tone =
    props.state === "current"
      ? "flex items-center gap-1.5 rounded-full border border-primary px-3 py-1 font-medium text-foreground"
      : props.state === "failed"
        ? "flex items-center gap-1.5 px-3 py-1 text-destructive"
        : "flex items-center gap-1.5 px-3 py-1 text-muted-foreground";
  return (
    <li aria-current={props.state === "current" ? "step" : undefined} className={tone}>
      {props.state === "done" ? <Check width={14} height={14} /> : null}
      {props.state === "failed" ? <X width={14} height={14} /> : null}
      {props.state === "skipped" ? <Minus width={14} height={14} /> : null}
      {props.label}
    </li>
  );
}

function StepBar(props: { task: BulkTask }) {
  const L = useLocalization();
  const { task } = props;
  const progress = stepProgress(task);
  const states = stepStates(task);

  return (
    <ol className="flex flex-wrap items-center gap-x-1 gap-y-2 text-sm">
      <Step label={L("App::BulkImport:Step:Preview")} state="done" />
      {/* progress.imported 数的是所有已处理的项（成功、失败、未执行），所以写「已处理」而不是「已导入」 */}
      <Step
        label={`${L("App::BulkImport:Processed")} ${progress.imported}/${progress.items}`}
        state={states.import}
      />
      {(task.recalculatePeriods?.length ?? 0) > 0 ? (
        <>
          <Step label={L("App::BulkImport:Step:Wait")} state={states.wait} />
          <Step
            label={L("App::BulkImport:Step:Recalculate", progress.runsSettled, progress.runs)}
            state={states.recalculate}
          />
        </>
      ) : null}
    </ol>
  );
}

function Alerts(props: { task: BulkTask }) {
  const L = useLocalization();
  const { task } = props;
  const status = task.status ?? 0;
  const periods = task.periods ?? [];
  const startFailed = periods.filter((p) => p.skip === PERIOD_SKIP_START_FAILED);
  // 发起失败的期已经带着等待超时的说明，任务级的同一句话就不再重复
  const timeoutShown = startFailed.some((p) => periodSkipKeys(p).length > 1);
  const affected = periods.filter((p) => p.skip === PERIOD_SKIP_FILE_FAILED);
  const notSelected = periods.filter((p) => p.skip === PERIOD_SKIP_NOT_SELECTED).map((p) => p.periodCode);

  return (
    <div className="space-y-2">
      {status === BULK_STATUS.Stopped ? (
        <Alert variant="destructive">
          <AlertDescription>
            <p className="font-medium">{L("App::BulkImport:StoppedTitle")}</p>
            <p>{L("App::BulkImport:StoppedBody", task.stopReason ?? "")}</p>
          </AlertDescription>
        </Alert>
      ) : task.stopReason ? (
        <WarningAlert>
          <span>{L("App::BulkImport:NotRecalculated")}</span>
          {affected.length > 0 ? (
            <span className="ml-2 inline-flex flex-wrap gap-x-3">
              {affected.map((p) =>
                p.periodCode ? (
                  <PermissionGuard key={p.periodCode} policy={AttendancePermissions.Periods.Default}>
                    <Link
                      to="/periods/$code"
                      params={{ code: p.periodCode }}
                      className="underline underline-offset-4"
                    >
                      {p.periodCode}
                    </Link>
                  </PermissionGuard>
                ) : null,
              )}
            </span>
          ) : null}
        </WarningAlert>
      ) : null}
      {task.waitTimedOut && !timeoutShown ? (
        <WarningAlert>{L("App::BulkImport:WaitTimedOut")}</WarningAlert>
      ) : null}
      {startFailed.length > 0 ? (
        <WarningAlert>
          <ul className="space-y-0.5">
            {startFailed.map((p) => (
              <li key={p.periodCode}>
                {p.periodCode}：{periodSkipKeys(p).map((k) => L(k)).join("；")}
              </li>
            ))}
          </ul>
        </WarningAlert>
      ) : null}
      {notSelected.length > 0 ? (
        <Alert>
          <AlertDescription>{L("App::BulkImport:NotSelectedNotice", notSelected.join("、"))}</AlertDescription>
        </Alert>
      ) : null}
    </div>
  );
}

function Fact(props: { label: string; children: React.ReactNode }) {
  return (
    <div className="space-y-0.5">
      <dt className="text-xs text-muted-foreground">{props.label}</dt>
      <dd className="text-sm">{props.children}</dd>
    </div>
  );
}

function ItemResultRows(props: { item: BulkItem; fileName: string | null; firstOfFile: boolean }) {
  const L = useLocalization();
  const [open, setOpen] = useState(false);
  const { item } = props;
  const batch = item.batch;
  const shown = itemCountsShown(item);
  const count = (n: number | undefined) => (shown ? (n ?? 0) : "—");
  const warnings = shown ? (batch?.rows ?? []) : [];
  const outcomeTone = item.excluded
    ? "neutral"
    : item.outcome === OUTCOME_IMPORTED
      ? "success"
      : item.outcome === OUTCOME_FAILED
        ? "error"
        : "neutral";

  return (
    <>
      <TableRow>
        <TableCell className="tabular-nums">{item.executionOrder}</TableCell>
        <TableCell>{props.firstOfFile ? props.fileName : null}</TableCell>
        <TableCell>
          <div className={props.firstOfFile ? undefined : "pl-4"}>
            <KindText item={item} />
          </div>
        </TableCell>
        <TableCell>
          <StatusBadge status={outcomeTone}>{L(itemOutcomeKey(item))}</StatusBadge>
          {!item.excluded && item.outcome === OUTCOME_FAILED && item.failureMessage ? (
            <p className="mt-1 text-xs text-destructive">{item.failureMessage}</p>
          ) : null}
        </TableCell>
        <TableCell className="text-right tabular-nums">{count(batch?.created)}</TableCell>
        <TableCell className="text-right tabular-nums">{count(batch?.updated)}</TableCell>
        <TableCell className="text-right tabular-nums">{count(batch?.revoked)}</TableCell>
        <TableCell className="text-right tabular-nums">{count(batch?.skipped)}</TableCell>
        <TableCell className="text-right tabular-nums">{count(batch?.failed)}</TableCell>
        <TableCell className="text-right">
          {warnings.length > 0 ? (
            <Button
              type="button"
              variant="link"
              size="sm"
              className="h-auto p-0 tabular-nums"
              aria-expanded={open}
              onClick={() => setOpen(!open)}
            >
              {warnings.length}
            </Button>
          ) : (
            <span className="tabular-nums">{shown ? 0 : "—"}</span>
          )}
        </TableCell>
        <TableCell className="whitespace-nowrap tabular-nums">
          {item.dataFrom || item.dataTo ? formatPeriod(item.dataFrom, item.dataTo, "—") : "—"}
        </TableCell>
        <TableCell className="text-right">
          {item.batchId ? (
            <Link
              to="/imports/$id"
              params={{ id: item.batchId }}
              className="underline underline-offset-4"
            >
              {L("App::ImportReport")}
            </Link>
          ) : null}
        </TableCell>
      </TableRow>
      {open ? (
        <TableRow>
          <TableCell />
          <TableCell colSpan={10}>
            <ul className="list-disc space-y-0.5 pl-4 text-sm text-muted-foreground">
              {warnings.map((w, index) => (
                <li key={w.id ?? index}>{w.message}</li>
              ))}
            </ul>
          </TableCell>
        </TableRow>
      ) : null}
    </>
  );
}

function ResultTable(props: { task: BulkTask }) {
  const L = useLocalization();
  const rows = previewRows(props.task);
  const imported = rows.filter((r) => r.item !== null);
  const notImported = rows.filter((r) => r.item === null);
  return (
    <div className="space-y-3">
      <TableFrame>
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{L("App::BulkImport:Column:Order")}</TableHead>
              <TableHead>{L("App::BulkImport:Column:File")}</TableHead>
              <TableHead>{L("App::BulkImport:Column:Kind")}</TableHead>
              <TableHead>{L("App::BulkImport:Column:Status")}</TableHead>
              <TableHead className="text-right">{L("App::BulkImport:Column:Created")}</TableHead>
              <TableHead className="text-right">{L("App::BulkImport:Column:Updated")}</TableHead>
              <TableHead className="text-right">{L("App::BulkImport:Column:Revoked")}</TableHead>
              <TableHead className="text-right">{L("App::BulkImport:Column:Skipped")}</TableHead>
              <TableHead className="text-right">{L("App::BulkImport:Column:Failed")}</TableHead>
              <TableHead className="text-right">{L("App::BulkImport:Column:Warnings")}</TableHead>
              <TableHead>{L("App::BulkImport:Column:DataRange")}</TableHead>
              <TableHead />
            </TableRow>
          </TableHeader>
          <TableBody>
            {imported.map((row, index) => (
              <ItemResultRows
                key={row.item!.id}
                item={row.item!}
                fileName={row.file.fileName ?? null}
                firstOfFile={index === 0 || imported[index - 1].file.id !== row.file.id}
              />
            ))}
          </TableBody>
        </Table>
      </TableFrame>
      {notImported.length > 0 ? (
        <details className="text-sm">
          <summary className="cursor-pointer text-muted-foreground">
            {L("App::BulkImport:NotImported")}（{notImported.length}）
          </summary>
          <ul className="mt-2 space-y-1 text-muted-foreground">
            {notImported.map((row) => (
              <li key={row.file.id}>
                {row.file.fileName}
                {row.file.message ? <span className="ml-2">{row.file.message}</span> : null}
              </li>
            ))}
          </ul>
        </details>
      ) : null}
    </div>
  );
}

function PeriodsCard(props: { task: BulkTask; onRefresh: () => void }) {
  const L = useLocalization();
  const periods = props.task.periods ?? [];
  if (periods.length === 0) return null;
  return (
    <div className="space-y-3">
      {periods.map((p, index) => {
        const pendingKey = periodPendingKey(props.task, p);
        return (
          <Card key={p.periodCode ?? index} className="gap-3 py-4">
            <CardHeader className="flex flex-wrap items-center justify-between gap-2 px-4">
              <CardDescription className="flex items-center gap-2">
                <span className="text-foreground">{p.periodCode}</span>
                <span className="tabular-nums">{formatPeriod(p.dateFrom, p.dateTo, "—")}</span>
              </CardDescription>
              {p.periodCode ? (
                <PermissionGuard policy={AttendancePermissions.Periods.Default}>
                  <Button asChild variant="outline" size="sm">
                    <Link to="/periods/$code" params={{ code: p.periodCode }}>
                      {L("App::BulkImport:OpenWorkbench")}
                    </Link>
                  </Button>
                </PermissionGuard>
              ) : null}
            </CardHeader>
            <CardContent className="space-y-2 px-4">
              {p.runId ? <RecalculationProgress runId={p.runId} onSettled={props.onRefresh} /> : null}
              {p.runId ? (
                <p className="text-sm text-muted-foreground">{L("App::RecalculationThenSummary")}</p>
              ) : null}
              {periodSkipKeys(p).length > 0 ? (
                <p className="text-sm text-muted-foreground">
                  {periodSkipKeys(p).map((k) => L(k)).join("；")}
                </p>
              ) : null}
              {pendingKey ? <p className="text-sm text-muted-foreground">{L(pendingKey)}</p> : null}
            </CardContent>
          </Card>
        );
      })}
    </div>
  );
}

export function ExecutionView(props: { task: BulkTask; onRefresh: () => void }) {
  const L = useLocalization();
  const { task } = props;
  const id = task.id ?? "";
  const write = useWriteBulkTask(id);
  const fail = useBulkTaskFailure(id);
  const inFlight = useMutationInFlight();
  const discard = usePostApiAttendanceBulkImportsIdDiscard(bulkTaskScope(id));
  const [discardOpen, setDiscardOpen] = useState(false);
  const status = task.status ?? 0;
  const statusKey = BULK_STATUS_KEYS[status];
  // 放弃自动核算只在还有核算没发起时有意义：导入中它还会被后续步骤决定，所以不提供
  const canDiscardAuto =
    status === BULK_STATUS.WaitingForJobs || status === BULK_STATUS.Recalculating;

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <dl className="flex flex-wrap gap-x-8 gap-y-3">
          <Fact label={L("App::BulkImport:Column:CreationTime")}>
            <Instant className="whitespace-nowrap" value={task.creationTime} />
          </Fact>
          <Fact label={L("App::BulkImport:Column:Initiator")}>{task.creatorName || "—"}</Fact>
          <Fact label={L("App::BulkImport:Column:Source")}>
            {BULK_SOURCE_KEYS[task.source ?? 0] ? L(BULK_SOURCE_KEYS[task.source ?? 0]) : "—"}
          </Fact>
          <Fact label={L("App::BulkImport:Column:Month")}>
            <span className="tabular-nums">{task.month?.slice(0, 7) || "—"}</span>
          </Fact>
          <Fact label={L("App::BulkImport:RecalculatePeriods")}>
            <span className="tabular-nums">
              {(task.recalculatePeriods?.length ?? 0) > 0
                ? task.recalculatePeriods!.join("、")
                : L("App::BulkImport:NoRecalculation")}
            </span>
          </Fact>
          <Fact label={L("App::BulkImport:Column:Status")}>
            <StatusBadge status={BULK_STATUS_TONE[status] ?? "neutral"}>
              {statusKey ? L(statusKey) : status}
            </StatusBadge>
          </Fact>
        </dl>
        {canDiscardAuto ? (
          <PermissionGuard policy={AttendancePermissions.Imports.Create}>
            <Button type="button" variant="outline" size="sm" onClick={() => setDiscardOpen(true)}>
              {L("App::BulkImport:DiscardAutoRecalc")}
            </Button>
          </PermissionGuard>
        ) : null}
      </div>

      <StepBar task={task} />
      <Alerts task={task} />
      <ResultTable task={task} />

      {(task.pendingAccountCount ?? 0) > 0 ? (
        <Card className="gap-2 py-4">
          <CardContent className="flex flex-wrap items-center justify-between gap-3 px-4 text-sm">
            <span>
              {L(
                "App::BulkImport:PendingAccounts",
                task.pendingAccountCount ?? 0,
                task.pendingRowCount ?? 0,
              )}
            </span>
            <PermissionGuard policy={AttendancePermissions.Employees.Default}>
              <Button asChild variant="outline" size="sm">
                <Link to="/wecom-accounts">{L("App::BulkImport:GoPendingAccounts")}</Link>
              </Button>
            </PermissionGuard>
          </CardContent>
        </Card>
      ) : null}

      <PeriodsCard task={task} onRefresh={props.onRefresh} />

      <ConfirmDialog
        open={discardOpen}
        onOpenChange={setDiscardOpen}
        title={L("App::BulkImport:DiscardAutoRecalc")}
        description={L("App::BulkImport:DiscardAutoRecalcConfirm")}
        confirmLabel={L("App::BulkImport:DiscardAutoRecalc")}
        onConfirm={async () => write(await discard.mutateAsync({ id }))}
        isDuplicate={() => inFlight(getPostApiAttendanceBulkImportsIdDiscardMutationOptions())}
        onError={fail}
      />
    </div>
  );
}
