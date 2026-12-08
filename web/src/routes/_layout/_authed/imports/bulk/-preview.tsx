import {
  PermissionGuard,
  useLocalization,
  usePermission,
} from "@jcoder-stack/abp-react/react";
import { useIsMutating } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useMemo, useRef, useState } from "react";
import { toast } from "sonner";
import {
  getPostApiAttendanceBulkImportsIdStartMutationOptions,
  getPutApiAttendanceBulkImportsIdItemsItemIdMutationOptions,
  usePostApiAttendanceBulkImportsIdStart,
  usePutApiAttendanceBulkImportsIdItemsItemId,
  usePutApiAttendanceBulkImportsIdOptions,
} from "@/api/endpoints/bulk-import/bulk-import";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatPeriod, todayIso } from "@/components/attendance/time";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
} from "@/components/ui/card";
import { Checkbox } from "@/components/ui/checkbox";
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Label } from "@/components/ui/label";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { AttendancePermissions } from "@/permissions";
import {
  BLOCKER_KEYS,
  type BulkFile,
  type BulkItem,
  type BulkTask,
  bulkMutationErrorAction,
  bulkTaskScope,
  createFailureMark,
  createSerialQueue,
  affectsCalculation,
  fileToggle,
  type ItemRow,
  needsRecalculation,
  monthMismatch,
  monthPeriodCode,
  periodChoices,
  previewRows,
  RECOGNITION_KEYS,
  replaceMonthPeriod,
  togglePeriod,
} from "@/routes/_layout/_authed/imports/-bulk-imports";
import {
  IMPORT_KIND,
  monthOptions,
} from "@/routes/_layout/_authed/imports/-imports";
import {
  DiscardTask,
  KindText,
  TableFrame,
  useBulkTaskFailure,
  useMutationInFlight,
  useWriteBulkTask,
  WarningAlert,
} from "@/routes/_layout/_authed/imports/bulk/-bulk-task";

const ISSUE_PARSE_ERROR = 0;
const ISSUE_UNMAPPED_LEAVE_TYPE = 1;
const MAX_SHOWN_ISSUES = 50;

function MonthDialog(props: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  current: string;
  onSubmit: (month: string) => Promise<void>;
  isDuplicate: () => boolean;
  onError: (error: unknown) => void;
  pending: boolean;
}) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const [month, setMonth] = useState(props.current);
  const today = useMemo(() => todayIso(timeZone, new Date()), [timeZone]);
  const options = useMemo(() => {
    const list = monthOptions(today, 18);
    // 任务上的月份可能早于候选范围，不补进去下拉就显示空白
    return props.current === "" || list.some((o) => o.value === props.current)
      ? list
      : [{ value: props.current, label: props.current.slice(0, 7) }, ...list];
  }, [today, props.current]);

  const submit = async () => {
    if (month === "" || props.isDuplicate()) return;
    try {
      await props.onSubmit(month);
      props.onOpenChange(false);
    } catch (error) {
      props.onError(error);
      // 任务状态已过期时再点一次也没用，关掉对话框，页面自己会刷到最新状态
      if (bulkMutationErrorAction(error) === "refresh")
        props.onOpenChange(false);
    }
  };

  return (
    <Dialog open={props.open} onOpenChange={props.onOpenChange}>
      <DialogContent className="sm:max-w-sm">
        <DialogHeader>
          <DialogTitle>{L("App::ImportMonth")}</DialogTitle>
        </DialogHeader>
        <div className="space-y-2">
          <Label htmlFor="bulk-month">{L("App::ImportMonth")}</Label>
          <Select value={month} onValueChange={setMonth}>
            <SelectTrigger id="bulk-month" className="w-full">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {options.map((option) => (
                <SelectItem key={option.value} value={option.value}>
                  {option.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>
        <DialogFooter>
          <Button
            type="button"
            variant="ghost"
            onClick={() => props.onOpenChange(false)}
          >
            {L("Form:Cancel")}
          </Button>
          <Button
            type="button"
            disabled={props.pending}
            onClick={() => void submit()}
          >
            {L("Form:Save")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

function unmappedLeaveTypes(task: BulkTask): [string, number][] {
  const counts = new Map<string, number>();
  for (const file of task.files ?? []) {
    for (const item of file.items ?? []) {
      if (item.excluded) continue;
      for (const issue of item.issues ?? []) {
        if (issue.kind !== ISSUE_UNMAPPED_LEAVE_TYPE) continue;
        const name = issue.message ?? "";
        counts.set(name, (counts.get(name) ?? 0) + (issue.count ?? 0));
      }
    }
  }
  return [...counts];
}

function Notices(props: { task: BulkTask }) {
  const L = useLocalization();
  const { task } = props;
  const mismatch = monthMismatch(task);
  const unmapped = unmappedLeaveTypes(task);
  const blockers = task.blockers ?? [];

  return (
    <div className="space-y-2">
      {mismatch ? (
        <WarningAlert>
          {L(
            "App::BulkImport:MonthMismatch",
            mismatch,
            task.month?.slice(0, 7) ?? "",
          )}
        </WarningAlert>
      ) : null}
      {unmapped.length > 0 ? (
        <WarningAlert>
          <span>
            {L(
              "App::BulkImport:UnmappedLeaveTypes",
              unmapped.length,
              unmapped.map(([name, count]) => `${name}（${count}）`).join("、"),
            )}
          </span>{" "}
          <PermissionGuard policy={AttendancePermissions.Settings.Default}>
            <Link
              to="/import-mappings"
              className="underline underline-offset-4"
            >
              {L("App::BulkImport:GoMappings")}
            </Link>
          </PermissionGuard>
        </WarningAlert>
      ) : null}
      {blockers.length > 0 ? (
        <Alert variant="destructive">
          <AlertDescription>
            <ul className="list-disc space-y-0.5 pl-4">
              {blockers.map((b) => (
                <li key={b}>{L(BLOCKER_KEYS[b])}</li>
              ))}
            </ul>
          </AlertDescription>
        </Alert>
      ) : null}
    </div>
  );
}

function RecalculatePeriodsPicker(props: {
  task: BulkTask;
  selected: readonly string[];
  editable: boolean;
  noPermission: boolean;
  onToggle: (code: string, checked: boolean) => void;
}) {
  const L = useLocalization();
  const { task } = props;
  const choices = periodChoices(task.estimatedPeriods ?? []);
  if (
    choices.selectable.length +
      choices.closed.length +
      choices.notStarted.length ===
    0
  )
    return null;
  const { selected } = props;
  const monthCode = monthPeriodCode(task.month);
  const chosen = choices.selectable.filter(
    (p) => p.periodCode && selected.includes(p.periodCode),
  );

  return (
    <div className="space-y-2 text-sm">
      <p className="text-muted-foreground">
        {L("App::BulkImport:RecalculatePeriods")}
      </p>
      <ul className="space-y-1">
        {choices.selectable.map((p) => {
          const code = p.periodCode ?? "";
          const label = (
            <span className="flex items-center gap-2">
              <span className="tabular-nums">{code}</span>
              <span className="tabular-nums text-muted-foreground">
                {formatPeriod(p.dateFrom, p.dateTo, "—")}
              </span>
              {code === monthCode ? (
                <Badge variant="secondary">
                  {L("App::BulkImport:MonthPeriodTag")}
                </Badge>
              ) : null}
            </span>
          );
          return (
            <li key={code} className="flex items-center gap-2">
              {props.editable ? (
                <>
                  <Checkbox
                    id={`bulk-period-${code}`}
                    checked={selected.includes(code)}
                    onCheckedChange={(checked) =>
                      props.onToggle(code, checked === true)
                    }
                  />
                  <Label htmlFor={`bulk-period-${code}`}>{label}</Label>
                </>
              ) : (
                label
              )}
            </li>
          );
        })}
      </ul>
      {choices.closed.length > 0 ? (
        <p className="text-muted-foreground">
          {L("App::BulkImport:PeriodEstimateClosed", choices.closed.join("、"))}
        </p>
      ) : null}
      {choices.notStarted.length > 0 ? (
        <p className="text-muted-foreground">
          {L(
            "App::BulkImport:PeriodsNotStarted",
            choices.notStarted.join("、"),
          )}
        </p>
      ) : null}
      {props.noPermission ? (
        <p className="text-muted-foreground">
          {L("App::BulkImport:ImportOnlyNoPermission")}
        </p>
      ) : chosen.length === 0 ? (
        <p className="text-muted-foreground">
          {L("App::BulkImport:ImportOnly")}
        </p>
      ) : null}
    </div>
  );
}

function ParseIssueList(props: { item: BulkItem }) {
  const L = useLocalization();
  const issues = (props.item.issues ?? [])
    .filter((i) => i.kind === ISSUE_PARSE_ERROR)
    .slice(0, MAX_SHOWN_ISSUES);
  const more = (props.item.parseErrorCount ?? 0) - issues.length;
  return (
    <div className="space-y-1">
      <table className="w-full text-xs">
        <thead className="text-left text-muted-foreground">
          <tr>
            <th className="pr-3 font-normal">{L("App::ImportRowNo")}</th>
            <th className="pr-3 font-normal">
              {L("App::ImportExternalRecordId")}
            </th>
            <th className="pr-3 font-normal">
              {L("App::ImportEmployeeExternalId")}
            </th>
            <th className="font-normal">{L("App::ImportRowMessage")}</th>
          </tr>
        </thead>
        <tbody>
          {issues.map((issue, index) => (
            <tr key={`${issue.rowNo}-${index}`} className="align-top">
              <td className="pr-3 tabular-nums">{issue.rowNo ?? "—"}</td>
              <td className="pr-3">{issue.externalRecordId ?? "—"}</td>
              <td className="pr-3">{issue.account ?? "—"}</td>
              <td>{issue.message}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {more > 0 ? (
        <p className="text-xs text-muted-foreground">
          {L("App::BulkImport:ParseIssuesMore", more)}
        </p>
      ) : null}
    </div>
  );
}

function PreviewItemRows(props: {
  row: ItemRow;
  firstOfFile: boolean;
  busy: boolean;
  onToggle: (item: BulkItem, excluded: boolean) => void;
  onToggleFile: (file: BulkFile) => void;
}) {
  const L = useLocalization();
  const [open, setOpen] = useState(false);
  const { file, item } = props.row;

  if (!item) {
    return (
      <TableRow className="text-muted-foreground">
        <TableCell />
        <TableCell>{file.fileName}</TableCell>
        <TableCell colSpan={5}>
          {file.recognition !== undefined && RECOGNITION_KEYS[file.recognition]
            ? L(RECOGNITION_KEYS[file.recognition])
            : null}
          {file.message ? <span className="ml-2">{file.message}</span> : null}
        </TableCell>
      </TableRow>
    );
  }

  const parseErrors = item.parseErrorCount ?? 0;
  return (
    <>
      <TableRow className={item.excluded ? "text-muted-foreground" : undefined}>
        <TableCell className="tabular-nums">{item.executionOrder}</TableCell>
        <TableCell>
          {props.firstOfFile ? file.fileName : null}
          {props.firstOfFile && fileToggle(file) ? (
            <PermissionGuard policy={AttendancePermissions.Imports.Create}>
              <div>
                <Button
                  type="button"
                  variant="link"
                  size="sm"
                  className="h-auto p-0 text-xs"
                  disabled={props.busy}
                  onClick={() => props.onToggleFile(file)}
                >
                  {L(
                    fileToggle(file)?.excluded
                      ? "App::BulkImport:ExcludeFile"
                      : "App::BulkImport:IncludeFile",
                  )}
                </Button>
              </div>
            </PermissionGuard>
          ) : null}
        </TableCell>
        <TableCell>
          <div className={props.firstOfFile ? undefined : "pl-4"}>
            <KindText item={item} />
          </div>
          {affectsCalculation(item.kind) ? null : (
            <p className="text-xs text-muted-foreground">
              {L(
                Number(item.kind) === IMPORT_KIND.FrontlineSheet
                  ? "App::BulkImport:FrontlineNeedsSummary"
                  : "App::BulkImport:NoCalculationKind",
              )}
            </p>
          )}
          {item.previewFailure ? (
            <p className="text-xs text-destructive">{item.previewFailure}</p>
          ) : null}
          {item.warning ? (
            <p className="text-xs text-status-warning">{item.warning}</p>
          ) : null}
        </TableCell>
        <TableCell className="text-right tabular-nums">
          {item.totalRows ?? 0}
        </TableCell>
        <TableCell className="whitespace-nowrap tabular-nums">
          {item.dataFrom || item.dataTo
            ? formatPeriod(item.dataFrom, item.dataTo, "—")
            : "—"}
        </TableCell>
        <TableCell>
          {parseErrors > 0 ? (
            <Button
              type="button"
              variant="link"
              size="sm"
              className="h-auto p-0 tabular-nums"
              aria-expanded={open}
              onClick={() => setOpen(!open)}
            >
              {parseErrors}
            </Button>
          ) : (
            <span className="tabular-nums">0</span>
          )}
        </TableCell>
        <TableCell className="text-right">
          <PermissionGuard policy={AttendancePermissions.Imports.Create}>
            <Button
              type="button"
              variant="ghost"
              size="sm"
              disabled={props.busy}
              onClick={() => props.onToggle(item, !item.excluded)}
            >
              {L(
                item.excluded
                  ? "App::BulkImport:Include"
                  : "App::BulkImport:Exclude",
              )}
            </Button>
          </PermissionGuard>
        </TableCell>
      </TableRow>
      {open ? (
        <TableRow>
          <TableCell />
          <TableCell colSpan={6}>
            <ParseIssueList item={item} />
          </TableCell>
        </TableRow>
      ) : null}
    </>
  );
}

function ItemsTable(props: {
  task: BulkTask;
  busy: boolean;
  onToggle: (item: BulkItem, excluded: boolean) => void;
  onToggleFile: (file: BulkFile) => void;
}) {
  const L = useLocalization();
  const rows = previewRows(props.task);
  return (
    <TableFrame>
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>{L("App::BulkImport:Column:Order")}</TableHead>
            <TableHead>{L("App::BulkImport:Column:File")}</TableHead>
            <TableHead>{L("App::BulkImport:Column:Kind")}</TableHead>
            <TableHead className="text-right">
              {L("App::BulkImport:Column:Rows")}
            </TableHead>
            <TableHead>{L("App::BulkImport:Column:DataRange")}</TableHead>
            <TableHead>{L("App::BulkImport:Column:ParseIssues")}</TableHead>
            <TableHead />
          </TableRow>
        </TableHeader>
        <TableBody>
          {rows.map((row, index) => (
            <PreviewItemRows
              key={row.item?.id ?? row.file.id}
              row={row}
              firstOfFile={
                index === 0 || rows[index - 1].file.id !== row.file.id
              }
              busy={props.busy}
              onToggle={props.onToggle}
              onToggleFile={props.onToggleFile}
            />
          ))}
        </TableBody>
      </Table>
    </TableFrame>
  );
}

function DryRunCards(props: { task: BulkTask }) {
  const L = useLocalization();
  const items = (props.task.files ?? [])
    .flatMap((f) => f.items ?? [])
    .filter(
      (i) =>
        (i.kind === IMPORT_KIND.HrRoster || i.kind === IMPORT_KIND.Schedule) &&
        !i.excluded,
    );
  return (
    <>
      {items.map((item) => {
        const batch = item.previewBatch;
        const isSchedule = item.kind === IMPORT_KIND.Schedule;
        const warnings = batch?.rows ?? [];
        const facts: [string, number][] = [
          ["App::ImportCreated", batch?.created ?? 0],
          ["App::ImportUpdated", batch?.updated ?? 0],
          ["App::BulkImport:Column:Skipped", batch?.skipped ?? 0],
          ["App::BulkImport:Column:Warnings", warnings.length],
          ["App::ImportFailed", batch?.failed ?? 0],
        ];
        return (
          <Card key={item.id} className="gap-3 py-4">
            <CardHeader className="flex flex-wrap items-center justify-between gap-2 px-4">
              <CardDescription>
                {L(
                  isSchedule
                    ? "App::BulkImport:ScheduleCard"
                    : "App::BulkImport:RosterCard",
                )}
              </CardDescription>
              {item.previewBatchId ? (
                <Link
                  to="/imports/$id"
                  params={{ id: item.previewBatchId }}
                  className="text-sm underline underline-offset-4"
                >
                  {L("App::BulkImport:OpenDryRunReport")}
                </Link>
              ) : null}
            </CardHeader>
            <CardContent className="space-y-3 px-4">
              {isSchedule ? (
                <p className="text-sm text-muted-foreground">
                  {L("App::BulkImport:ScheduleTrialNote")}
                </p>
              ) : null}
              {item.rosterPreviewFailure ? (
                <p className="text-sm text-destructive">
                  {item.rosterPreviewFailure}
                </p>
              ) : (
                <dl className="flex flex-wrap gap-x-6 gap-y-1 text-sm">
                  {facts.map(([label, value]) => (
                    <div key={label} className="flex items-baseline gap-2">
                      <dt className="text-muted-foreground">{L(label)}</dt>
                      <dd className="tabular-nums">{value}</dd>
                    </div>
                  ))}
                </dl>
              )}
              {warnings.length > 0 ? (
                <ul className="list-disc space-y-0.5 pl-4 text-sm text-muted-foreground">
                  {warnings.map((w, index) => (
                    <li key={w.id ?? index}>{w.message}</li>
                  ))}
                </ul>
              ) : null}
            </CardContent>
          </Card>
        );
      })}
    </>
  );
}

export function PreviewView(props: { task: BulkTask }) {
  const L = useLocalization();
  const { task } = props;
  const id = task.id ?? "";
  const write = useWriteBulkTask(id);
  const fail = useBulkTaskFailure(id);
  const inFlight = useMutationInFlight();
  const canRecalculate = usePermission(
    AttendancePermissions.Calculation.Recalculate,
  );
  const canCreate = usePermission(AttendancePermissions.Imports.Create);
  const [monthOpen, setMonthOpen] = useState(false);

  const scope = bulkTaskScope(id);
  const updateOptions = usePutApiAttendanceBulkImportsIdOptions(scope);
  const updateItem = usePutApiAttendanceBulkImportsIdItemsItemId(scope);
  const start = usePostApiAttendanceBulkImportsIdStart(scope);

  const changeOptions = async (
    month: string | null,
    recalculatePeriods: string[],
  ) =>
    write(
      await updateOptions.mutateAsync({
        id,
        data: { month, recalculatePeriods },
      }),
    );

  // 勾选先落在草稿里，请求走自己的串行队列逐个发：每个请求在轮到它时才读最新的草稿，
  // 连点的几次合并成不超过 N 个顺序请求，最后一个带着完整清单；改月份和开始导入也排进同一条队。
  // 队列空闲后草稿让位给服务端状态；排在开始导入前面的勾选或改月份没保存成功时，开始导入不发出
  const draftRef = useRef<string[] | null>(null);
  const [draft, setDraft] = useState<string[] | null>(null);
  const latestTask = useRef(task);
  latestTask.current = task;
  const [queue] = useState(createSerialQueue);
  const [failureMark] = useState(createFailureMark);
  const startQueuedRef = useRef(false);
  const monthQueuedRef = useRef(false);
  const currentSelection = () =>
    draftRef.current ?? latestTask.current.recalculatePeriods ?? [];
  const setDraftSelection = (next: string[] | null) => {
    draftRef.current = next;
    setDraft(next);
  };
  const togglePeriodSelection = (code: string, checked: boolean) => {
    setDraftSelection(togglePeriod(currentSelection(), code, checked));
    void queue
      .enqueue(
        failureMark.track(() =>
          changeOptions(latestTask.current.month ?? null, currentSelection()),
        ),
      )
      .then(() => {
        if (queue.isIdle()) setDraftSelection(null);
      })
      .catch((error) => {
        // 后面还有排队的勾选时留着草稿，下一个请求会带着完整清单重发
        if (queue.isIdle()) setDraftSelection(null);
        fail(error);
      });
  };

  const changeMonth = (month: string) => {
    monthQueuedRef.current = true;
    return queue
      .enqueue(
        failureMark.track(() => {
          // 换月后的清单写回草稿，排在后面的勾选才会在它的基础上改，而不是把旧月份那一期勾回去
          const replaced = replaceMonthPeriod(
            currentSelection(),
            latestTask.current.month,
            month,
          );
          setDraftSelection(replaced);
          return changeOptions(month, replaced);
        }),
      )
      .finally(() => {
        monthQueuedRef.current = false;
        if (queue.isIdle()) setDraftSelection(null);
      });
  };

  const startImport = () => {
    if (
      startQueuedRef.current ||
      inFlight(getPostApiAttendanceBulkImportsIdStartMutationOptions())
    )
      return;
    startQueuedRef.current = true;
    failureMark.reset();
    void queue
      .enqueue(async () => {
        // 排在前面的勾选没存上时，服务端按旧清单重算，与界面上看到的不一致
        if (failureMark.hasFailed()) {
          toast.info(L("App::BulkImport:StartSkippedSelectionNotSaved"));
          return;
        }
        write(await start.mutateAsync({ id }));
      })
      .catch(fail)
      .finally(() => {
        startQueuedRef.current = false;
        failureMark.reset();
        if (queue.isIdle()) setDraftSelection(null);
      });
  };

  // 不同项的开关都是合法操作，不丢弃，交给 mutation scope 排队；但在途时按钮灰掉，免得连点出一串排队的请求
  const itemUpdating =
    useIsMutating({
      mutationKey:
        getPutApiAttendanceBulkImportsIdItemsItemIdMutationOptions()
          .mutationKey,
    }) > 0;
  const [fileBusy, setFileBusy] = useState(false);
  const busy = fileBusy || itemUpdating;
  // 逐项请求，每个响应都是最新的任务 DTO，最后一个写回缓存即可；中途失败时已成功的项也要写回，免得界面落后于后端
  const toggleFile = async (file: BulkFile) => {
    const toggle = fileToggle(file);
    if (!toggle || busy) return;
    setFileBusy(true);
    let latest: BulkTask | undefined;
    let failed: unknown;
    try {
      for (const itemId of toggle.itemIds) {
        latest = await updateItem.mutateAsync({
          id,
          itemId,
          data: { excluded: toggle.excluded },
        });
      }
    } catch (error) {
      failed = error;
    } finally {
      if (latest) await write(latest);
      if (failed !== undefined) fail(failed);
      setFileBusy(false);
    }
  };

  const blockers = task.blockers ?? [];

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center gap-x-6 gap-y-2 text-sm">
        <div className="flex items-center gap-2">
          <span className="text-muted-foreground">{L("App::ImportMonth")}</span>
          <span className="tabular-nums">{task.month?.slice(0, 7) || "—"}</span>
          <PermissionGuard policy={AttendancePermissions.Imports.Create}>
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => setMonthOpen(true)}
            >
              {L("App::BulkImport:ChangeMonth")}
            </Button>
          </PermissionGuard>
        </div>
      </div>

      {needsRecalculation(
        (task.files ?? []).flatMap((f) => f.items ?? []),
      ) ? (
        <RecalculatePeriodsPicker
          task={task}
          selected={draft ?? task.recalculatePeriods ?? []}
          editable={canRecalculate && canCreate}
          noPermission={!canRecalculate}
          onToggle={togglePeriodSelection}
        />
      ) : null}

      <Notices task={task} />

      <ItemsTable
        task={task}
        busy={busy}
        onToggleFile={(file) => void toggleFile(file)}
        onToggle={(item, excluded) => {
          if (!item.id || busy) return;
          void updateItem
            .mutateAsync({ id, itemId: item.id, data: { excluded } })
            .then(write)
            .catch(fail);
        }}
      />

      <DryRunCards task={task} />

      <p className="text-sm text-muted-foreground">
        {L("App::BulkImport:ApprovalResultsLater")}
      </p>

      <div className="flex flex-wrap items-start gap-3">
        <DiscardTask id={id} />
        {blockers.length === 0 ? (
          <PermissionGuard policy={AttendancePermissions.Imports.Create}>
            <Button
              type="button"
              disabled={start.isPending}
              onClick={startImport}
            >
              {L("App::BulkImport:Start")}
            </Button>
          </PermissionGuard>
        ) : (
          <div className="space-y-1 text-sm">
            <p className="text-muted-foreground">
              {L("App::BulkImport:CannotStart")}
            </p>
            <ul className="list-disc pl-4">
              {blockers.map((b) => (
                <li key={b}>{L(BLOCKER_KEYS[b])}</li>
              ))}
            </ul>
          </div>
        )}
      </div>

      {monthOpen ? (
        <MonthDialog
          open={monthOpen}
          onOpenChange={setMonthOpen}
          current={task.month ?? ""}
          onSubmit={changeMonth}
          isDuplicate={() => monthQueuedRef.current}
          onError={fail}
          pending={updateOptions.isPending}
        />
      ) : null}
    </div>
  );
}
