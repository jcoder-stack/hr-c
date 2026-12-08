import {
  type Localize,
  useLocalization,
  usePermissionChecker,
} from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { Ban, Eye, Undo2 } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceCorrectionsByEmployeeEmployeeIdQueryKey,
  useGetApiAttendanceCorrectionsByEmployeeEmployeeId,
  usePostApiAttendanceCorrectionsIdRevoke,
} from "@/api/endpoints/correction/correction";
import { getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey } from "@/api/endpoints/period-summary/period-summary";
import type {
  JcStackAttendanceCorrectionCorrectionDto as CorrectionDto,
  JcStackAttendanceSettlementEmployeePeriodDayDto as DayDto,
} from "@/api/models";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import {
  CORRECTION_KIND,
  CORRECTION_KIND_KEYS,
  CORRECTION_STATUS,
  CORRECTION_STATUS_KEYS,
  CORRECTION_STATUS_TONE,
} from "@/components/attendance/corrections";
import { canRevokeConfirmations, revokeDescription } from "@/components/attendance/confirm-review";
import { Instant } from "@/components/attendance/tenant-time-zone";
import { DataTable } from "@/components/data-table/data-table";
import { DataTableToolbar } from "@/components/data-table/data-table-toolbar";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { useDataTable } from "@/components/data-table/use-data-table";
import { useDataTableState } from "@/components/data-table/use-data-table-state";
import { Button } from "@/components/ui/button";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import { AttendancePermissions } from "@/permissions";
import { CorrectionSheet } from "@/routes/_layout/_authed/corrections/-correction-sheet";
import { RowCountFooter } from "@/routes/_layout/_authed/periods/$code/-day-cells";
import { useFollowRecalculation } from "@/routes/_layout/_authed/periods/$code/-follow-recalculation";
import { ReasonDialog } from "@/routes/_layout/_authed/periods/$code/-reason-dialog";
import { RevokeConfirmationsDialog } from "@/routes/_layout/_authed/periods/$code/-revoke-confirmations-dialog";

const MAX_REVOKE_REASON_LENGTH = 512;

// Radix 的 Select 不接受空字符串作为选项值，用一个哨兵值代表「全部」
const ALL = "all";

function KindCell(props: { kind: number | undefined }) {
  const L = useLocalization();
  if (props.kind === undefined) return null;
  return <span>{L(CORRECTION_KIND_KEYS[props.kind])}</span>;
}

function StatusCell(props: { status: number | undefined }) {
  const L = useLocalization();
  if (props.status === undefined) return null;
  return (
    <StatusBadge status={CORRECTION_STATUS_TONE[props.status] ?? "neutral"}>
      {L(CORRECTION_STATUS_KEYS[props.status])}
    </StatusBadge>
  );
}

const col = createAbpColumns<CorrectionDto>();

const columns: TableColumnDef<CorrectionDto>[] = [
  col.display({
    id: "dates",
    header: columnHeader("App::CorrectionDates"),
    cell: ({ row }) => (
      <span className="whitespace-nowrap tabular-nums">
        {row.original.dateFrom}
        {row.original.dateTo === row.original.dateFrom ? "" : ` ~ ${row.original.dateTo}`}
      </span>
    ),
  }),
  col.display({
    id: "kind",
    header: columnHeader("App::CorrectionKind"),
    cell: ({ row }) => <KindCell kind={row.original.kind} />,
  }),
  col.display({
    id: "detail",
    header: columnHeader("App::CorrectionDetail"),
    cell: ({ row }) => (
      <span className="block max-w-56 truncate" title={row.original.detail ?? undefined}>
        {row.original.detail}
      </span>
    ),
  }),
  col.display({
    id: "reason",
    header: columnHeader("App::CorrectionReason"),
    cell: ({ row }) => (
      <span
        className="block max-w-64 truncate text-muted-foreground"
        title={row.original.reason ?? undefined}
      >
        {row.original.reason}
      </span>
    ),
  }),
  col.display({
    id: "attachments",
    header: columnHeader("App::CorrectionAttachmentCount"),
    meta: { align: "right" },
    cell: ({ row }) => (
      <span className="tabular-nums">{row.original.attachments?.length ?? 0}</span>
    ),
  }),
  col.display({
    id: "creator",
    header: columnHeader("App::CorrectionCreator"),
    cell: ({ row }) => (
      <span className="whitespace-nowrap">
        {row.original.creatorName ?? "—"}
        <Instant className="ml-2 text-muted-foreground" value={row.original.creationTime} />
      </span>
    ),
  }),
  col.display({
    id: "status",
    header: columnHeader("App::CorrectionStatus"),
    cell: ({ row }) => <StatusCell status={row.original.status} />,
  }),
];

/** 搜索覆盖表上的每一段文本：日期、形式、纠正内容、理由、创建人与状态。
 *  形式和状态另有下拉，两者互补——下拉是收敛到一类，搜索是一次性找到那一条。
 *  附件数不进：那列是个计数，数字子串只会误命中。 */
function searchText(correction: CorrectionDto, L: Localize): string {
  const kindKey = correction.kind === undefined ? "" : CORRECTION_KIND_KEYS[correction.kind];
  const statusKey = correction.status === undefined ? "" : CORRECTION_STATUS_KEYS[correction.status];
  return [
    correction.dateFrom ?? "",
    correction.dateTo ?? "",
    kindKey ? L(kindKey) : "",
    correction.detail ?? "",
    correction.reason ?? "",
    correction.creatorName ?? "",
    statusKey ? L(statusKey) : "",
  ]
    .join(" ")
    .toLowerCase();
}

/**
 * 逐日页的一个视图：这个人这个周期做过的纠正。复核是「一个人一个月」的活，
 * 看完切回日历即可；跨员工、跨周期的追查在结算菜单的「人工纠正」页。
 */
export function DayCorrectionsView(props: {
  employeeId: string;
  employeeName?: string;
  periodCode: string;
  dateFrom: string;
  dateTo: string;
  days: DayDto[];
}) {
  const L = useLocalization();
  const can = usePermissionChecker();
  const queryClient = useQueryClient();
  const [detail, setDetail] = useState<CorrectionDto | null>(null);
  const [revoking, setRevoking] = useState<CorrectionDto | null>(null);
  const [revokingAll, setRevokingAll] = useState(false);
  const [kind, setKind] = useState(ALL);
  const [status, setStatus] = useState(ALL);
  const state = useDataTableState();
  const { filter } = state.params;

  const canRevoke = can(AttendancePermissions.Corrections.Revoke);
  const showRevokeAll = canRevoke && canRevokeConfirmations(props.days);
  const query = useGetApiAttendanceCorrectionsByEmployeeEmployeeId(props.employeeId, {
    from: props.dateFrom,
    to: props.dateTo,
  });
  const revokeMutation = usePostApiAttendanceCorrectionsIdRevoke();
  const revokeAsync = revokeMutation.mutateAsync;
  const followRecalculation = useFollowRecalculation(props.periodCode, props.employeeId);
  const all = query.data?.items ?? [];
  // 一个人一个周期至多几十条，筛选与搜索都在客户端做就够，省一次往返
  const rows = useMemo(() => {
    const term = filter.trim().toLowerCase();
    return all.filter(
      (item) =>
        (kind === ALL || String(item.kind) === kind) &&
        (status === ALL || String(item.status) === status) &&
        (!term || searchText(item, L).includes(term)),
    );
  }, [all, kind, status, filter, L]);

  const actions = useCallback(
    (record: CorrectionDto) => (
      <div className="flex justify-end gap-1">
        <Button variant="ghost" size="sm" onClick={() => setDetail(record)}>
          <Eye width={14} height={14} />
          {L("App::CorrectionView")}
        </Button>
        {canRevoke && record.status !== CORRECTION_STATUS.Revoked ? (
          <Button variant="ghost" size="sm" onClick={() => setRevoking(record)}>
            <Ban width={14} height={14} />
            {L("App::CorrectionRevoke")}
          </Button>
        ) : null}
      </div>
    ),
    [canRevoke, L],
  );

  const allColumns = useMemo<TableColumnDef<CorrectionDto>[]>(
    () => [
      ...columns,
      {
        id: "actions",
        header: () => null,
        meta: { align: "right" },
        cell: ({ row }) => actions(row.original),
      },
    ],
    [actions],
  );
  const table = useDataTable({ columns: allColumns, data: rows, state });

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap gap-2">
        <Select value={kind} onValueChange={setKind}>
          <SelectTrigger className="w-44" size="sm">
            <SelectValue placeholder={L("App::CorrectionKind")} />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value={ALL}>{L("App::CorrectionAllKinds")}</SelectItem>
            {Object.values(CORRECTION_KIND).map((value) => (
              <SelectItem key={value} value={String(value)}>
                {L(CORRECTION_KIND_KEYS[value])}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <Select value={status} onValueChange={setStatus}>
          <SelectTrigger className="w-36" size="sm">
            <SelectValue placeholder={L("App::CorrectionStatus")} />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value={ALL}>{L("App::CorrectionAllStatuses")}</SelectItem>
            {Object.values(CORRECTION_STATUS).map((value) => (
              <SelectItem key={value} value={String(value)}>
                {L(CORRECTION_STATUS_KEYS[value])}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        {showRevokeAll ? (
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="ml-auto"
            onClick={() => setRevokingAll(true)}
          >
            <Undo2 width={14} height={14} />
            {L("App::RevokeConfirmationsAction")}
          </Button>
        ) : null}
      </div>

      <DataTable
        table={table}
        loading={query.isPending}
        // 搜不到不等于这个人这个周期没纠正过，两种空态不能共用一句话
        empty={filter ? L("Table:Empty") : L("App::CorrectionEmptyForEmployee")}
        footer={() => <RowCountFooter count={rows.length} />}
        onRowClick={(record) => setDetail(record)}
      >
        <DataTableToolbar table={table} searchPlaceholder={L("App::DayCorrectionSearchHint")} />
      </DataTable>

      {detail ? (
        <CorrectionSheet
          correction={detail}
          open
          onOpenChange={(open) => (open ? undefined : setDetail(null))}
        />
      ) : null}

      {revokingAll ? (
        <RevokeConfirmationsDialog
          onOpenChange={setRevokingAll}
          employeeId={props.employeeId}
          employeeName={props.employeeName}
          periodCode={props.periodCode}
        />
      ) : null}

      {revoking ? (
        <ReasonDialog
          open
          onOpenChange={(open) => (open ? undefined : setRevoking(null))}
          title={L("App::CorrectionRevoke")}
          description={revokeDescription(revoking, L)}
          fieldId="correction-revoke-reason"
          label={L("App::CorrectionRevokeReason")}
          requiredMessage={L("Form:Required")}
          maxLength={MAX_REVOKE_REASON_LENGTH}
          confirmLabel={L("App::CorrectionRevoke")}
          submit={async (reason) => {
            const revoke = () => revokeAsync({ id: revoking.id ?? "", data: { reason } });
            // 确认与以系统为准只记结论，作废它们不改数字，也就没有重算可等
            if (revoking.kind === CORRECTION_KIND.Confirm || revoking.kind === CORRECTION_KIND.KeepSystem) {
              await revoke();
              toast.success(L("App::CorrectionRevoked"));
            } else {
              await followRecalculation("App::CorrectionRevokedRecalculating", revoke);
            }
            // 作废会改这个月的日结果，逐日页与纠正列表都要重取
            await Promise.all([
              queryClient.invalidateQueries({
                queryKey: getGetApiAttendanceCorrectionsByEmployeeEmployeeIdQueryKey(
                  props.employeeId,
                ),
              }),
              queryClient.invalidateQueries({
                queryKey: getGetApiAttendancePeriodsCodeEmployeesEmployeeIdQueryKey(
                  props.periodCode,
                  props.employeeId,
                ),
              }),
            ]);
            setRevoking(null);
          }}
        />
      ) : null}
    </div>
  );
}
