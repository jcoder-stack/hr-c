import { useLocalization, usePermissionChecker } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { Ban, Download } from "lucide-react";
import { useCallback, useMemo, useState } from "react";
import { toast } from "sonner";
import {
  getGetApiAttendanceCorrectionsQueryKey,
  useGetApiAttendanceCorrections,
  usePostApiAttendanceCorrectionsIdRevoke,
} from "@/api/endpoints/correction/correction";
import { useGetApiAttendancePeriods } from "@/api/endpoints/period/period";
import type {
  GetApiAttendanceCorrectionsParams,
  JcStackAttendanceCorrectionCorrectionDto as CorrectionDto,
} from "@/api/models";
import {
  JcStackAttendanceCorrectionCorrectionKind,
  JcStackAttendanceCorrectionCorrectionStatus,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import {
  CORRECTION_KIND_KEYS,
  CORRECTION_STATUS,
  CORRECTION_STATUS_KEYS,
  CORRECTION_STATUS_TONE,
} from "@/components/attendance/corrections";
import { revokeDescription } from "@/components/attendance/confirm-review";
import { exportUrl } from "@/components/attendance/download";
import { loadEmployeeOptions } from "@/components/attendance/lookups";
import { Instant, tenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { toDateInput, todayIso } from "@/components/attendance/time";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { Button } from "@/components/ui/button";
import { DropdownMenuItem } from "@/components/ui/dropdown-menu";
import { AttendancePermissions } from "@/permissions";
import { CorrectionSheet } from "@/routes/_layout/_authed/corrections/-correction-sheet";
import {
  pickWorkingPeriod,
  sortPeriodsByDateFromDesc,
} from "@/routes/_layout/_authed/periods/-periods";
import { ReasonDialog } from "@/routes/_layout/_authed/periods/$code/-reason-dialog";

export const Route = createFileRoute("/_layout/_authed/corrections/")({
  // 周期下拉与「导出 CSV」都要读周期，Periods 策略与 Corrections 策略得同时满足
  beforeLoad: requirePermission([
    AttendancePermissions.Corrections.Default,
    AttendancePermissions.Periods.Default,
  ]),
  // 「今天」在 loader 里算，免得服务端与浏览器在水合时选出不同的默认周期
  loader: ({ context }) => ({ today: todayIso(tenantTimeZone(context.appState.config)) }),
  component: CorrectionsPage,
});

const KIND_VALUES = Object.values(JcStackAttendanceCorrectionCorrectionKind);
const STATUS_VALUES = Object.values(JcStackAttendanceCorrectionCorrectionStatus);

const MAX_REVOKE_REASON_LENGTH = 512;

function toCorrectionParams(params: ListParams): GetApiAttendanceCorrectionsParams {
  return {
    EmployeeId: params.EmployeeId ? String(params.EmployeeId) : undefined,
    Kind: KIND_VALUES.find((value) => String(value) === params.Kind),
    Status: STATUS_VALUES.find((value) => String(value) === params.Status),
    SkipCount: params.SkipCount,
    MaxResultCount: params.MaxResultCount,
  };
}

/** 端点按日期区间查而不认周期号；周期未选时与首页落点同一期（正在结算的那期）。
 *  不能取起始日期最新的一期：派生逻辑会提前建出未来周期。 */
function usePeriodScope(code: string) {
  const { today } = Route.useLoaderData();
  const query = useGetApiAttendancePeriods({});
  const items = useMemo(
    () => sortPeriodsByDateFromDesc(query.data?.items ?? []),
    [query.data],
  );
  const selected = code
    ? items.find((item) => item.code === code)
    : (pickWorkingPeriod(items, today) ?? items[0]);
  return { items, selected, isPending: query.isPending, isError: query.isError };
}

/** 区间未知时必须让查询挂起：`From`/`To` 缺省会被后端的非空 `DateOnly` 判成 400。 */
function useCorrectionList(
  params: ListParams,
  options?: { query?: { placeholderData?: typeof keepPreviousData } },
) {
  const scope = usePeriodScope(params.PeriodCode ? String(params.PeriodCode) : "");
  const from = toDateInput(scope.selected?.dateFrom);
  const to = toDateInput(scope.selected?.dateTo);
  const query = useGetApiAttendanceCorrections(
    { ...toCorrectionParams(params), From: from, To: to },
    {
      query: {
        enabled: Boolean(from && to),
        placeholderData: options?.query?.placeholderData,
      },
    },
  );
  return {
    ...query,
    isPending: scope.isPending || query.isPending,
    isFetching: query.isFetching,
    isError: scope.isError || query.isError,
    data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
  };
}

const correctionService = createCrudService({
  useList: useCorrectionList,
  listKey: getGetApiAttendanceCorrectionsQueryKey,
  policy: AttendancePermissions.Corrections.Default,
  supportsFilter: false,
});

function KindCell(props: { kind: number | undefined }) {
  const L = useLocalization();
  if (props.kind === undefined) return null;
  const key = CORRECTION_KIND_KEYS[props.kind];
  return <span>{key ? L(key) : props.kind}</span>;
}

function StatusCell(props: { status: number | undefined }) {
  const L = useLocalization();
  if (props.status === undefined) return null;
  const key = CORRECTION_STATUS_KEYS[props.status];
  return (
    <StatusBadge status={CORRECTION_STATUS_TONE[props.status] ?? "neutral"}>
      {key ? L(key) : props.status}
    </StatusBadge>
  );
}

/** 理由是追查的主线索，宽度紧张时截断，靠 title 补全文。 */
function ReasonCell(props: { reason: string | null | undefined }) {
  const text = props.reason ?? "";
  return (
    <span className="block max-w-64 truncate" title={text || undefined}>
      {text}
    </span>
  );
}

const col = createAbpColumns<CorrectionDto>();

/** 端点的 `Sorting` 不认这些列名，全部关掉排序，不给一个点了不动的箭头。 */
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
    id: "employee",
    header: columnHeader("App::SummaryEmployee"),
    cell: ({ row }) => <span>{row.original.employeeName ?? row.original.employeeNo ?? "—"}</span>,
  }),
  col.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  col.display({
    id: "kind",
    header: columnHeader("App::CorrectionKind"),
    cell: ({ row }) => <KindCell kind={row.original.kind} />,
  }),
  col.display({
    id: "detail",
    header: columnHeader("App::CorrectionDetail"),
    cell: ({ row }) => <ReasonCell reason={row.original.detail} />,
  }),
  col.display({
    id: "reason",
    header: columnHeader("App::CorrectionReason"),
    cell: ({ row }) => <ReasonCell reason={row.original.reason} />,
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

function CorrectionsPage() {
  const L = useLocalization();
  const can = usePermissionChecker();
  const queryClient = useQueryClient();
  const [detail, setDetail] = useState<CorrectionDto | null>(null);
  const [revoking, setRevoking] = useState<CorrectionDto | null>(null);

  const canRevoke = can(AttendancePermissions.Corrections.Revoke);
  const revokeMutation = usePostApiAttendanceCorrectionsIdRevoke();
  const revokeAsync = revokeMutation.mutateAsync;

  const rowMenu = useCallback(
    (record: CorrectionDto) => (
      <>
        <DropdownMenuItem
          onSelect={(event) => {
            event.preventDefault();
            setDetail(record);
          }}
        >
          <Download width={14} height={14} />
          {L("App::CorrectionView")}
        </DropdownMenuItem>
        {canRevoke && record.status !== CORRECTION_STATUS.Revoked ? (
          <DropdownMenuItem
            variant="destructive"
            onSelect={(event) => {
              event.preventDefault();
              setRevoking(record);
            }}
          >
            <Ban width={14} height={14} />
            {L("App::CorrectionRevoke")}
          </DropdownMenuItem>
        ) : null}
      </>
    ),
    [canRevoke, L],
  );

  const t = useAbpTable(correctionService, {
    columns,
    row: { delete: false, menu: rowMenu, click: (record) => setDetail(record) },
    query: { defaults: { PeriodCode: "", EmployeeId: "", Kind: "", Status: "" } },
  });

  const submittedParams = t.getListParams() as Record<string, unknown>;
  const scope = usePeriodScope(
    typeof submittedParams.PeriodCode === "string" ? submittedParams.PeriodCode : "",
  );
  const periodOptions = useMemo(
    () => scope.items.map((item) => ({ value: item.code ?? "", label: item.code ?? "" })),
    [scope.items],
  );
  const exportCode = scope.selected?.code;

  return (
    <section className="space-y-4">
      <div>
        <h1 className="text-2xl font-normal">{L("App::Corrections")}</h1>
        {/* 这一页是可筛选的清单，不是某一期的专属页面，所以周期不进标题，进标题下这行。
            但它必须出现：周期筛选的默认值是「当前结算周期」——一个相对指代，
            屏幕上不写出解析结果，空列表就会被读成「这一期没有纠正」。 */}
        {scope.selected ? (
          <p className="text-sm text-muted-foreground tabular-nums">
            {[scope.selected.code, `${toDateInput(scope.selected.dateFrom)} ~ ${toDateInput(scope.selected.dateTo)}`]
              .filter(Boolean)
              .join(" · ")}
          </p>
        ) : null}
      </div>

      <t.Table empty={L("App::CorrectionEmpty", scope.selected?.code ?? "")}>
        <t.Toolbar>
          {exportCode ? (
            <Button asChild variant="outline" size="sm">
              <a href={exportUrl("corrections", exportCode)}>
                <Download width={14} height={14} />
                {L("App::CorrectionExport")}
              </a>
            </Button>
          ) : null}
        </t.Toolbar>

        <t.QueryForm>
          <t.queryForm.AppField name="PeriodCode">
            {(field) => (
              <field.SelectField
                label={L("App::PeriodCode")}
                options={[{ value: "", label: L("App::CorrectionLatestPeriod") }, ...periodOptions]}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="EmployeeId">
            {(field) => (
              <field.ComboboxField
                label={L("App::SummaryEmployee")}
                loadOptions={loadEmployeeOptions}
                placeholder={L("App::All")}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="Kind">
            {(field) => (
              <field.SelectField
                label={L("App::CorrectionKind")}
                options={[
                  { value: "", label: L("App::All") },
                  ...KIND_VALUES.map((value) => ({
                    value: String(value),
                    label: L(CORRECTION_KIND_KEYS[value]),
                  })),
                ]}
              />
            )}
          </t.queryForm.AppField>

          <t.queryForm.AppField name="Status">
            {(field) => (
              <field.SelectField
                label={L("App::CorrectionStatus")}
                options={[
                  { value: "", label: L("App::All") },
                  ...STATUS_VALUES.map((value) => ({
                    value: String(value),
                    label: L(CORRECTION_STATUS_KEYS[value]),
                  })),
                ]}
              />
            )}
          </t.queryForm.AppField>
        </t.QueryForm>
      </t.Table>

      {detail ? (
        <CorrectionSheet
          correction={detail}
          open
          onOpenChange={(open) => (open ? undefined : setDetail(null))}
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
            await revokeAsync({ id: revoking.id ?? "", data: { reason } });
            toast.success(L("App::CorrectionRevoked"));
            await queryClient.invalidateQueries({
              queryKey: getGetApiAttendanceCorrectionsQueryKey(),
            });
            setRevoking(null);
          }}
        />
      ) : null}
    </section>
  );
}
