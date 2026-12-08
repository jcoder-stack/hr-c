import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { createFileRoute, useNavigate } from "@tanstack/react-router";
import { useCallback } from "react";
import {
  getGetApiAttendanceBulkImportsQueryKey,
  useGetApiAttendanceBulkImports,
} from "@/api/endpoints/bulk-import/bulk-import";
import type {
  GetApiAttendanceBulkImportsParams,
  JcStackAttendanceImportBulkImportTaskSummaryDto as TaskSummary,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { Instant } from "@/components/attendance/tenant-time-zone";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { AttendancePermissions } from "@/permissions";
import {
  BULK_SOURCE_KEYS,
  BULK_STATUS_KEYS,
  BULK_STATUS_TONE,
} from "@/routes/_layout/_authed/imports/-bulk-imports";

export const Route = createFileRoute("/_layout/_authed/imports/bulk/")({
  beforeLoad: requirePermission(AttendancePermissions.Imports.Default),
  component: BulkImportsPage,
});

function toListParams(params: ListParams): GetApiAttendanceBulkImportsParams {
  return { SkipCount: params.SkipCount, MaxResultCount: params.MaxResultCount };
}

/** 后端返回 PagedResultDto，按服务端分页接：全量塞进带分页脚的表格，页脚会谎报总数。 */
function useBulkImportList(
  params: ListParams,
  options?: { query?: { placeholderData?: typeof keepPreviousData } },
) {
  const query = useGetApiAttendanceBulkImports(toListParams(params), {
    query: { placeholderData: options?.query?.placeholderData },
  });
  return {
    ...query,
    data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
  };
}

const bulkImportService = createCrudService({
  useList: useBulkImportList,
  listKey: getGetApiAttendanceBulkImportsQueryKey,
  policy: AttendancePermissions.Imports.Default,
  supportsFilter: false,
});

function StatusCell(props: { status: number | undefined }) {
  const L = useLocalization();
  const status = props.status ?? 0;
  const key = BULK_STATUS_KEYS[status];
  return (
    <StatusBadge status={BULK_STATUS_TONE[status] ?? "neutral"}>{key ? L(key) : status}</StatusBadge>
  );
}

function RecalculationCell(props: { row: TaskSummary }) {
  const L = useLocalization();
  const { runCount = 0, skippedPeriodCount = 0 } = props.row;
  if (runCount > 0) return <span>{L("App::BulkImport:RunsStarted", runCount)}</span>;
  if (skippedPeriodCount > 0) {
    return <span className="text-muted-foreground">{L("App::BulkImport:RunsSkipped")}</span>;
  }
  return <span className="text-muted-foreground">—</span>;
}

const col = createAbpColumns<TaskSummary>();

const columns: TableColumnDef<TaskSummary>[] = [
  col.display({
    id: "creationTime",
    header: columnHeader("App::BulkImport:Column:CreationTime"),
    cell: ({ row }) => <Instant className="whitespace-nowrap" value={row.original.creationTime} />,
  }),
  col.text("creatorName", "App::BulkImport:Column:Initiator", { enableSorting: false }),
  col.enum("source", "App::BulkImport:Column:Source", {
    map: BULK_SOURCE_KEYS,
    enableSorting: false,
  }),
  col.display({
    id: "month",
    header: columnHeader("App::BulkImport:Column:Month"),
    cell: ({ row }) => (
      <span className="tabular-nums">{row.original.month?.slice(0, 7) || "—"}</span>
    ),
  }),
  {
    accessorKey: "fileCount",
    header: columnHeader("App::BulkImport:Column:FileCount"),
    meta: { align: "right" },
    cell: ({ row }) => <span className="tabular-nums">{row.original.fileCount ?? 0}</span>,
    enableSorting: false,
  },
  col.display({
    id: "status",
    header: columnHeader("App::BulkImport:Column:Status"),
    cell: ({ row }) => <StatusCell status={row.original.status} />,
  }),
  col.display({
    id: "recalculation",
    header: columnHeader("App::BulkImport:Column:Recalculation"),
    cell: ({ row }) => <RecalculationCell row={row.original} />,
  }),
];

function BulkImportsPage() {
  const L = useLocalization();
  const navigate = useNavigate();

  const open = useCallback(
    (record: TaskSummary) => {
      if (record.id) void navigate({ to: "/imports/bulk/$id", params: { id: record.id } });
    },
    [navigate],
  );

  const t = useAbpTable(bulkImportService, {
    columns,
    row: { click: open },
  });

  return (
    <section className="space-y-4">
      <h1 className="text-2xl font-normal">{L("App::BulkImport:Records")}</h1>
      <t.Table empty={L("App::BulkImport:Empty")} />
    </section>
  );
}
