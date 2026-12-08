import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { createFileRoute, Link } from "@tanstack/react-router";
import { Layers, Upload } from "lucide-react";
import { useState } from "react";
import { useGetApiAttendanceBulkImportsActive } from "@/api/endpoints/bulk-import/bulk-import";
import {
  getGetApiAttendanceImportsQueryKey,
  useGetApiAttendanceImports,
} from "@/api/endpoints/import/import";
import type {
  GetApiAttendanceImportsParams,
  JcStackAttendanceImportImportBatchDto,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { Instant, useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant, formatPeriod } from "@/components/attendance/time";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { AttendancePermissions } from "@/permissions";
import { BulkImportDialog } from "@/routes/_layout/_authed/imports/-bulk-import-dialog";
import { BULK_STATUS, BULK_STATUS_KEYS } from "@/routes/_layout/_authed/imports/-bulk-imports";
import { ImportDialog } from "@/routes/_layout/_authed/imports/-import-dialog";
import {
  IMPORT_KIND_KEYS,
  IMPORT_ORIGIN_KEYS,
  IMPORT_STATUS_KEYS,
  IMPORT_STATUS_TONE,
  toImportKind,
  toImportOrigin,
} from "@/routes/_layout/_authed/imports/-imports";

export const Route = createFileRoute("/_layout/_authed/imports/")({
  beforeLoad: requirePermission(AttendancePermissions.Imports.Default),
  component: ImportsPage,
});

/** 种类、来源用三态字符串：`pruneEmpty` 只剔 `""`/`undefined`，写成数字默认值会让筛选计数在默认态就显示 1。 */
function toImportParams(params: ListParams): GetApiAttendanceImportsParams {
  return {
    Filter: params.Filter,
    Kind: toImportKind(params.Kind),
    Origin: toImportOrigin(params.Origin),
    SkipCount: params.SkipCount,
    MaxResultCount: params.MaxResultCount,
  };
}

function useImportList(
  params: ListParams,
  options?: { query?: { placeholderData?: typeof keepPreviousData } },
) {
  const query = useGetApiAttendanceImports(toImportParams(params), {
    query: { placeholderData: options?.query?.placeholderData },
  });
  return {
    ...query,
    data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
  };
}

const importService = createCrudService({
  useList: useImportList,
  listKey: getGetApiAttendanceImportsQueryKey,
  policy: AttendancePermissions.Imports.Default,
  supportsFilter: true,
});

function StatusCell(props: { status: number | undefined }) {
  const L = useLocalization();
  if (props.status === undefined) return null;
  const key = IMPORT_STATUS_KEYS[props.status];
  return (
    <StatusBadge status={IMPORT_STATUS_TONE[props.status] ?? "neutral"}>
      {key ? L(key) : props.status}
    </StatusBadge>
  );
}

function DryRunCell(props: { dryRun: boolean | undefined }) {
  const L = useLocalization();
  const dryRun = props.dryRun === true;
  // 「否」也要写出来。原来的 "—" 是「没有值」，可这一列永远有值——试跑与否是导入时就定了的，
  // 拿缺失符号去表示「不是试跑」，等于让人分不清没查到和查到了是假。
  return (
    <span className={dryRun ? undefined : "text-muted-foreground"}>
      {L(dryRun ? "Table:Yes" : "Table:No")}
    </span>
  );
}

function DataRangeCell(props: { from: string | null | undefined; to: string | null | undefined }) {
  return (
    <span className="whitespace-nowrap tabular-nums">
      {formatPeriod(props.from, props.to, "—")}
    </span>
  );
}

const col = createAbpColumns<JcStackAttendanceImportImportBatchDto>();

/** 端点没有 `Sorting`，每列都关掉排序，不给 HR 一个点了不动的箭头。 */
const countColumn = (
  key: "totalRows" | "created" | "updated" | "revoked" | "skipped" | "failed",
  label: string,
): TableColumnDef<JcStackAttendanceImportImportBatchDto> => ({
  accessorKey: key,
  header: columnHeader(label),
  meta: { align: "right" },
  cell: ({ row }) => <span className="tabular-nums">{row.original[key] ?? 0}</span>,
  enableSorting: false,
});

const columns: TableColumnDef<JcStackAttendanceImportImportBatchDto>[] = [
  col.enum("kind", "App::ImportKind", { map: IMPORT_KIND_KEYS, enableSorting: false }),
  col.enum("origin", "App::ImportOrigin", { map: IMPORT_ORIGIN_KEYS, enableSorting: false }),
  col.display({
    id: "fileName",
    header: columnHeader("App::ImportFileName"),
    cell: ({ row }) => {
      const id = row.original.id;
      const fileName = row.original.fileName ?? "";
      if (!id) return fileName;
      return (
        <Link to="/imports/$id" params={{ id }} className="underline-offset-4 hover:underline">
          {fileName}
        </Link>
      );
    },
  }),
  col.display({
    id: "dryRun",
    header: columnHeader("App::ImportDryRun"),
    cell: ({ row }) => <DryRunCell dryRun={row.original.dryRun} />,
  }),
  col.display({
    id: "status",
    header: columnHeader("App::ImportStatus"),
    cell: ({ row }) => <StatusCell status={row.original.status} />,
  }),
  col.display({
    id: "dataRange",
    header: columnHeader("App::ImportDataRange"),
    cell: ({ row }) => <DataRangeCell from={row.original.dataFrom} to={row.original.dataTo} />,
  }),
  countColumn("totalRows", "App::ImportTotalRows"),
  countColumn("created", "App::ImportCreated"),
  countColumn("updated", "App::ImportUpdated"),
  countColumn("revoked", "App::ImportRevoked"),
  countColumn("skipped", "App::ImportSkipped"),
  countColumn("failed", "App::ImportFailed"),
  col.display({
    id: "creationTime",
    header: columnHeader("App::ImportTime"),
    cell: ({ row }) => <Instant className="whitespace-nowrap" value={row.original.creationTime} />,
  }),
];

/** 没有未结束的批量导入时接口返回 204，data 运行时是 null，生成类型却是非空。 */
function ActiveBulkImportBanner() {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const { data: task } = useGetApiAttendanceBulkImportsActive();
  if (task == null || !task.id) return null;
  const awaiting = task.status === BULK_STATUS.AwaitingConfirmation;
  const statusKey = BULK_STATUS_KEYS[task.status ?? 0];
  return (
    <Alert>
      <Layers width={16} height={16} />
      <AlertDescription className="flex flex-wrap items-center gap-x-3">
        <span className="text-foreground">
          {awaiting
            ? L(
                "App::BulkImport:Banner:Awaiting",
                task.fileCount ?? 0,
                formatInstant(task.creationTime, timeZone),
              )
            : L("App::BulkImport:Banner:Running", statusKey ? L(statusKey) : "")}
        </span>
        <Link
          to="/imports/bulk/$id"
          params={{ id: task.id }}
          className="underline underline-offset-4"
        >
          {L("App::BulkImport:Open")}
        </Link>
      </AlertDescription>
    </Alert>
  );
}

function ImportsPage() {
  const L = useLocalization();
  const [uploadOpen, setUploadOpen] = useState(false);
  const [bulkOpen, setBulkOpen] = useState(false);

  const t = useAbpTable(importService, {
    columns,
    query: { defaults: { Kind: "", Origin: "0" } },
  });

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::Imports")}</h1>

      <ActiveBulkImportBanner />

      <t.Table empty={L("App::ImportEmpty")}>
        <t.QueryForm>
          <t.queryForm.AppField name="Kind">
            {(field) => (
              <field.SelectField
                label={L("App::ImportKind")}
                options={[
                  { value: "", label: L("App::All") },
                  { value: "0", label: L("App::ImportKind:Punch") },
                  { value: "1", label: L("App::ImportKind:Leave") },
                  { value: "2", label: L("App::ImportKind:Outing") },
                  { value: "3", label: L("App::ImportKind:BusinessTrip") },
                  { value: "4", label: L("App::ImportKind:Makeup") },
                  { value: "5", label: L("App::ImportKind:Roster") },
                  { value: "6", label: L("App::ImportKind:Schedule") },
                  { value: "7", label: L("App::ImportKind:Termination") },
                  { value: "8", label: L("App::ImportKind:Tag") },
                  { value: "9", label: L("App::ImportKind:HrRoster") },
                  { value: "10", label: L("App::ImportKind:Overtime") },
                  { value: "11", label: L("App::ImportKind:FrontlineSheet") },
                  { value: "12", label: L("App::ImportKind:OvertimeMachine") },
                ]}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="Origin">
            {(field) => (
              <field.SelectField
                label={L("App::ImportOrigin")}
                options={[
                  { value: "0", label: L("App::ImportOrigin:Upload") },
                  { value: "1", label: L("App::ImportOrigin:Sync") },
                ]}
              />
            )}
          </t.queryForm.AppField>
        </t.QueryForm>

        <t.Toolbar>
          <PermissionGuard policy={AttendancePermissions.Imports.Create}>
            <Button type="button" size="sm" onClick={() => setUploadOpen(true)}>
              <Upload width={14} height={14} />
              {L("App::ImportUpload")}
            </Button>
          </PermissionGuard>
          <PermissionGuard policy={AttendancePermissions.Imports.Create}>
            <Button type="button" size="sm" variant="outline" onClick={() => setBulkOpen(true)}>
              <Layers width={14} height={14} />
              {L("App::BulkImport")}
            </Button>
          </PermissionGuard>
          <Button asChild size="sm" variant="ghost">
            <Link to="/imports/bulk">{L("App::BulkImport:Records")}</Link>
          </Button>
        </t.Toolbar>
      </t.Table>

      {uploadOpen && <ImportDialog open={uploadOpen} onOpenChange={setUploadOpen} />}
      {bulkOpen && <BulkImportDialog open={bulkOpen} onOpenChange={setBulkOpen} />}
    </section>
  );
}
