import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute, Link } from "@tanstack/react-router";
import { Loader2, Undo2 } from "lucide-react";
import { type ReactNode, useMemo, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceImportsIdQueryKey,
  getGetApiAttendanceImportsQueryKey,
  useGetApiAttendanceImportsId,
  usePostApiAttendanceImportsIdRollback,
} from "@/api/endpoints/import/import";
import type { JcStackAttendanceImportImportBatchRowDto as ImportRowDto } from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant, formatPeriod } from "@/components/attendance/time";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { FormErrorSummary } from "@/components/form/form-error-summary";
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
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
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";
import {
  canRollback,
  IMPORT_KIND,
  notBoundSkipCount,
  showNotBoundHint,
  IMPORT_KIND_KEYS,
  isInPlaceUpdate,
  IMPORT_STATUS_KEYS,
  IMPORT_STATUS_TONE,
  ROW_OUTCOME_KEYS,
  ROW_OUTCOME_TONE,
  SKIP_REASON_KEYS,
} from "@/routes/_layout/_authed/imports/-imports";
import { refreshOvertimeMachine } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";
import { scheduleRecalculationNotice } from "@/routes/_layout/_authed/imports/-import-guide";
import { ImportNextStepCard } from "@/routes/_layout/_authed/imports/-import-guide-view";

export const Route = createFileRoute("/_layout/_authed/imports/$id")({
  beforeLoad: requirePermission(AttendancePermissions.Imports.Default),
  component: ImportReportPage,
});

/** 详情端点一次返回全部异常行，没有行级分页参数；按结果筛完再切片喂给 `useAbpTable`，
 *  否则页脚翻页不动数据。`id` 是路径参数，hook 提不到模块级，按 `id` 造一个。 */
function createRowListHook(id: string) {
  return function useRowList(params: ListParams) {
    const query = useGetApiAttendanceImportsId(id);
    const outcome = String(params.Outcome ?? "");
    const rows = useMemo(() => {
      const all = query.data?.rows ?? [];
      return outcome === "" ? all : all.filter((row) => String(row.outcome) === outcome);
    }, [query.data, outcome]);
    const skip = params.SkipCount;
    const take = params.MaxResultCount;
    const pageItems = useMemo(() => rows.slice(skip, skip + take), [rows, skip, take]);
    return { ...query, data: { items: pageItems, totalCount: rows.length } };
  };
}

function OutcomeCell(props: { outcome: number | undefined }) {
  const L = useLocalization();
  if (props.outcome === undefined) return null;
  const key = ROW_OUTCOME_KEYS[props.outcome];
  return (
    <StatusBadge status={ROW_OUTCOME_TONE[props.outcome] ?? "neutral"}>
      {key ? L(key) : props.outcome}
    </StatusBadge>
  );
}

/** rowNo 为 0 不是第 0 行，是这条错误不属于任何一行——整批级的问题（表头对不上、文件读不开）。
 *  按数字直接打印会摆出一个不存在的行号，让人去源文件里白找一趟。 */
function RowNoCell(props: { rowNo: number | undefined }) {
  const L = useLocalization();
  return props.rowNo ? (
    <span className="tabular-nums">{props.rowNo}</span>
  ) : (
    <span className="text-muted-foreground">{L("App::ImportRowWhole")}</span>
  );
}

const col = createAbpColumns<ImportRowDto>();

/** 行随详情整体返回、在客户端切片，没有服务端排序可接，每列都关掉排序。 */
const columns: TableColumnDef<ImportRowDto>[] = [
  col.display({
    id: "rowNo",
    header: columnHeader("App::ImportRowNo"),
    meta: { align: "right" },
    cell: ({ row }) => <RowNoCell rowNo={row.original.rowNo} />,
  }),
  col.display({
    id: "outcome",
    header: columnHeader("App::ImportRowOutcome"),
    cell: ({ row }) => <OutcomeCell outcome={row.original.outcome} />,
  }),
  col.display({
    id: "externalRecordId",
    header: columnHeader("App::ImportExternalRecordId"),
    cell: ({ row }) => (
      <span className="tabular-nums">{row.original.externalRecordId || "—"}</span>
    ),
  }),
  col.display({
    id: "employeeExternalId",
    header: columnHeader("App::ImportEmployeeExternalId"),
    cell: ({ row }) => <span>{row.original.employeeExternalId || "—"}</span>,
  }),
  col.display({
    id: "message",
    header: columnHeader("App::ImportRowMessage"),
    cell: ({ row }) => (
      <span className="whitespace-pre-wrap">{row.original.message || "—"}</span>
    ),
  }),
];

function KindLabel(props: { kind: number | undefined }) {
  const L = useLocalization();
  if (props.kind === undefined) return "—";
  const key = IMPORT_KIND_KEYS[props.kind];
  return <>{key ? L(key) : props.kind}</>;
}

function StatusLabel(props: { status: number | undefined }) {
  const L = useLocalization();
  if (props.status === undefined) return "—";
  const key = IMPORT_STATUS_KEYS[props.status];
  return (
    <StatusBadge status={IMPORT_STATUS_TONE[props.status] ?? "neutral"}>
      {key ? L(key) : props.status}
    </StatusBadge>
  );
}

function Fact(props: { label: string; children: ReactNode }) {
  return (
    <div className="space-y-1">
      <p className="text-sm text-muted-foreground">{props.label}</p>
      <div className="text-sm">{props.children}</div>
    </div>
  );
}

function ImportReportPage() {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const { id } = Route.useParams();
  const queryClient = useQueryClient();
  const showBackendError = useBackendErrorToast();
  const [confirming, setConfirming] = useState(false);
  const [rollbackOpen, setRollbackOpen] = useState(false);

  const query = useGetApiAttendanceImportsId(id);
  const batch = query.data;
  const notBoundHint = batch !== undefined && showNotBoundHint(batch);
  const notBoundCount = notBoundSkipCount(batch?.skips);

  const service = useMemo(
    () =>
      createCrudService({
        useList: createRowListHook(id),
        listKey: () => getGetApiAttendanceImportsIdQueryKey(id),
        policy: AttendancePermissions.Imports.Default,
        supportsFilter: false,
      }),
    [id],
  );

  const t = useAbpTable(service, {
    columns,
    query: { defaults: { Outcome: "" } },
  });

  const rollback = usePostApiAttendanceImportsIdRollback();

  const confirmRollback = async () => {
    setConfirming(true);
    try {
      const rolledBack = await rollback.mutateAsync({ id });
      toast.success(L("App::ImportRolledBack"));
      const notice = scheduleRecalculationNotice(rolledBack);
      if (notice) toast[notice.tone](L(notice.key, String(notice.count ?? "")));
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceImportsIdQueryKey(id) });
      await queryClient.invalidateQueries({ queryKey: getGetApiAttendanceImportsQueryKey() });
      if (batch?.kind === IMPORT_KIND.OvertimeMachine) await refreshOvertimeMachine(queryClient);
      setRollbackOpen(false);
    } catch (error) {
      showBackendError(error);
    } finally {
      setConfirming(false);
    }
  };

  // rows 只记需要人看的行（失败 / 已撤销 / 警告 / 封账导致的跳过），普通跳过只计数不落行，
  // 所以「全导进去了」要看 rows 本身是否为空，不能拿计数推——与「筛掉了」是两种截然不同的空。
  const nothingWentWrong = (batch?.rows?.length ?? 0) === 0;

  return (
    <section className="space-y-4">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-normal">{L("App::ImportReport")}</h1>
          <p className="text-sm text-muted-foreground">{batch?.fileName}</p>
        </div>
        <Link
          to="/imports"
          className="text-sm text-muted-foreground underline-offset-4 hover:underline"
        >
          {L("App::BackToImports")}
        </Link>
      </div>

      {query.isError ? (
        <FormErrorSummary errors={[L("Crud:OperationFailed")]} />
      ) : query.isPending ? (
        <Skeleton className="h-40 rounded-xl" />
      ) : batch ? (
        <>
          <div className="grid gap-4 rounded-xl border border-border p-4 sm:grid-cols-3">
            <Fact label={L("App::ImportKind")}>
              <KindLabel kind={batch.kind} />
            </Fact>
            <Fact label={L("App::ImportStatus")}>
              <StatusLabel status={batch.status} />
            </Fact>
            <Fact label={L("App::ImportDryRun")}>
              <span className={batch.dryRun === true ? undefined : "text-muted-foreground"}>
                {L(batch.dryRun === true ? "Table:Yes" : "Table:No")}
              </span>
            </Fact>
            <Fact label={L("App::ImportDataRange")}>
              <span className="tabular-nums">{formatPeriod(batch.dataFrom, batch.dataTo, "—")}</span>
            </Fact>
            <Fact label={L("App::ImportTime")}>
              <span className="tabular-nums">{formatInstant(batch.creationTime, timeZone) || "—"}</span>
            </Fact>
            <Fact label={L("App::ImportTotalRows")}>
              <span className="tabular-nums">{batch.totalRows ?? 0}</span>
            </Fact>
            <Fact label={L("App::ImportCreated")}>
              <span className="tabular-nums">{batch.created ?? 0}</span>
            </Fact>
            <Fact label={L("App::ImportUpdated")}>
              <span className="tabular-nums">{batch.updated ?? 0}</span>
            </Fact>
            <Fact label={L("App::ImportRevoked")}>
              <span className="tabular-nums">{batch.revoked ?? 0}</span>
            </Fact>
            <Fact label={L("App::ImportSkipped")}>
              <span className="tabular-nums">{batch.skipped ?? 0}</span>
            </Fact>
            <Fact label={L("App::ImportFailed")}>
              <span className="tabular-nums">{batch.failed ?? 0}</span>
            </Fact>
          </div>

          <ImportNextStepCard batch={batch} />

          {/* 光有一个跳过数没法判断该不该担心：2026-08 的 24140 行跳过 5245，其中 4637 是已批准的
              请假——企微一个排班槽位一行，请假的槽位上本来就没有卡可导。原因一直算出来了，
              以前只是没落库。 */}
          {(batch.skipped ?? 0) > 0 && (batch.skips?.length ?? 0) > 0 ? (
            <div className="space-y-2 rounded-xl border border-border p-4">
              {notBoundHint ? (
                <PermissionGuard policy={AttendancePermissions.Employees.Default}>
                  <p className="text-sm text-muted-foreground">
                    {L("App::ImportNotBoundHint", notBoundCount)}{" "}
                    <Link to="/wecom-accounts" className="underline-offset-4 hover:underline">
                      {L("App::GoToWecomAccounts")}
                    </Link>
                  </p>
                </PermissionGuard>
              ) : null}
              <p className="text-sm text-muted-foreground">{L("App::ImportSkipBreakdown")}</p>
              <dl className="grid gap-x-6 gap-y-1 sm:grid-cols-2">
                {batch.skips!.map((skip) => (
                  <div key={skip.reason} className="flex items-baseline justify-between gap-4 text-sm">
                    <dt>{L(SKIP_REASON_KEYS[skip.reason ?? 0] ?? SKIP_REASON_KEYS[0])}</dt>
                    <dd className="tabular-nums">{(skip.count ?? 0).toLocaleString("en-US")}</dd>
                  </div>
                ))}
              </dl>
            </div>
          ) : null}

          {batch.failureMessage ? (
            <Alert variant="destructive">
              <AlertTitle>{L("App::ImportFailureMessage")}</AlertTitle>
              <AlertDescription>
                <span className="whitespace-pre-wrap">{batch.failureMessage}</span>
              </AlertDescription>
            </Alert>
          ) : null}

          <PermissionGuard policy={AttendancePermissions.Imports.Rollback}>
            {/* 同类只能从最新一批往回退；被覆盖时按钮整个不出现（点了必被拒），改说原因并把人带到那一批。 */}
            {isInPlaceUpdate(batch.kind) ? (
              <p className="text-sm text-muted-foreground">{L("App::RosterNotRollbackable")}</p>
            ) : canRollback(batch) && batch.supersededByBatchId ? (
              <p className="text-sm text-muted-foreground">
                {L("App::ImportSuperseded")}{" "}
                <Link
                  to="/imports/$id"
                  params={{ id: batch.supersededByBatchId }}
                  className="underline-offset-4 hover:underline"
                >
                  {L("App::ImportSupersededOpen")}
                </Link>
              </p>
            ) : canRollback(batch) ? (
              <div>
                <Button type="button" variant="outline" onClick={() => setRollbackOpen(true)}>
                  <Undo2 width={14} height={14} />
                  {L("App::ImportRollback")}
                </Button>
              </div>
            ) : null}
          </PermissionGuard>

      <t.Table empty={L(nothingWentWrong ? "App::ImportRowsAllOk" : "App::ImportRowsEmpty")}>
        <t.QueryForm>
          <t.queryForm.AppField name="Outcome">
            {(field) => (
              <field.SelectField
                label={L("App::ImportRowOutcome")}
                options={[
                  { value: "", label: L("App::All") },
                  { value: "0", label: L("App::ImportRowOutcome:Failed") },
                  { value: "1", label: L("App::ImportRowOutcome:Revoked") },
                  { value: "2", label: L("App::ImportRowOutcome:Warning") },
                  { value: "3", label: L("App::ImportRowOutcome:Skipped") },
                ]}
              />
            )}
          </t.queryForm.AppField>
        </t.QueryForm>
      </t.Table>
        </>
      ) : null}


      <AlertDialog
        open={rollbackOpen}
        onOpenChange={(open) => {
          if (!open && !confirming) setRollbackOpen(false);
        }}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{L("App::ImportRollbackConfirmTitle")}</AlertDialogTitle>
            <AlertDialogDescription>
              {L("App::ImportRollbackConfirmDescription")}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={confirming}>{L("Form:Cancel")}</AlertDialogCancel>
            <AlertDialogAction
              disabled={confirming}
              onClick={(event) => {
                // AlertDialogAction 是 Radix Close：默认点击会在同一事件里关闭本层，
                // 让 onOpenChange 抢在请求之前跑。阻止默认行为，改由 confirmRollback 成功后关闭。
                event.preventDefault();
                void confirmRollback();
              }}
            >
              {confirming && <Loader2 className="animate-spin" />}
              {L("App::ImportRollback")}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  );
}
