import { useLocalization } from "@jcoder-stack/abp-react/react";
import { useQueryClient } from "@tanstack/react-query";
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { TriangleAlert } from "lucide-react";
import { type FormEvent, useMemo, useState } from "react";
import { z } from "zod";
import {
  getGetApiAttendancePeriodsCodeWecomReconcileQueryKey,
  useGetApiAttendancePeriodsCodeWecomReconcile,
  usePostApiAttendancePeriodsCodeWecomReconcile,
} from "@/api/endpoints/we-com-reconcile/we-com-reconcile";
import type {
  JcStackAttendanceSettlementWeComReconcileColumnDto as ColumnSummary,
  JcStackAttendanceSettlementWeComReconcileResultDto as Result,
  JcStackAttendanceSettlementWeComReconcileWhoDto as Who,
} from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { useBackendErrorToast } from "@/components/attendance/backend-error-toast";
import { CELL_TRIGGER_META } from "@/components/attendance/cell-trigger";
import { isPresumedPresent } from "@/components/attendance/settlement-mode";
import { useTenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { formatInstant } from "@/components/attendance/time";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { AttendancePermissions } from "@/permissions";
import { CELL_STATUS, type DiffRow, diffRows, formatNumber } from "@/routes/_layout/_authed/reconcile/-wecom-reconcile";
import { PeriodPicker } from "@/routes/_layout/_authed/reconcile/-period-picker";
import { SavedLine } from "@/routes/_layout/_authed/reconcile/-saved-line";
import { EmployeePeriodLink } from "@/routes/_layout/_authed/periods/-employee-period-popup";

/** 对账只读：周期查看权限即可。月报只在这次请求里读，结果留在页面状态里，离开即没有。 */
export const Route = createFileRoute("/_layout/_authed/reconcile/wecom")({
  validateSearch: z.object({ period: z.string().optional() }),
  beforeLoad: requirePermission(AttendancePermissions.Periods.Default),
  component: WeComReconcilePage,
});

const ALL = "__all__";

function WeComReconcilePage() {
  const L = useLocalization();
  const { period } = Route.useSearch();
  const navigate = useNavigate({ from: Route.fullPath });
  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <h1 className="text-2xl font-normal">{L("App::WeComReconcile:Title")}</h1>
        <div className="flex items-center gap-3">
          <PeriodPicker value={period} onChange={(code) => navigate({ search: { period: code } })} />
          {period ? (
            <Link
              to="/periods/$code"
              params={{ code: period }}
              className="text-sm text-muted-foreground underline-offset-4 hover:underline"
            >
              {L("App::BackToWorkbench")}
            </Link>
          ) : null}
        </div>
      </div>
      {period ? (
        <WeComReconcile key={period} code={period} />
      ) : (
        <p className="text-sm text-muted-foreground">{L("App::Reconcile:PickPeriodFirst")}</p>
      )}
    </section>
  );
}

function WeComReconcile({ code }: { code: string }) {
  const L = useLocalization();
  const showError = useBackendErrorToast();
  const queryClient = useQueryClient();
  const saved = useGetApiAttendancePeriodsCodeWecomReconcile(code);
  const reconcile = usePostApiAttendancePeriodsCodeWecomReconcile();
  const [file, setFile] = useState<File | null>(null);
  const result = saved.data?.savedAtUtc ? saved.data : null;

  const onSubmit = (event: FormEvent) => {
    event.preventDefault();
    if (!file) return;
    reconcile.mutate(
      { code, data: { File: file } },
      {
        onSuccess: (r) => queryClient.setQueryData(getGetApiAttendancePeriodsCodeWecomReconcileQueryKey(code), r),
        onError: showError,
      },
    );
  };

  return (
    <div className="space-y-4">
      <form onSubmit={onSubmit} className="space-y-3 rounded-xl border bg-card p-4 text-sm">
        <ul className="list-disc space-y-1 pl-5 text-muted-foreground">
          <li>{L("App::WeComReconcile:RuleFile")}</li>
          <li>{L("App::WeComReconcile:RuleColumns")}</li>
          <li>{L("App::WeComReconcile:RuleMode")}</li>
          <li>{L("App::WeComReconcile:RuleSaved")}</li>
        </ul>
        <div className="flex flex-wrap items-center gap-3">
          <Input
            type="file"
            accept=".xlsx"
            aria-label={L("App::WeComReconcile:File")}
            className="max-w-sm"
            onChange={(event) => setFile(event.target.files?.[0] ?? null)}
          />
          <Button type="submit" disabled={!file || reconcile.isPending}>
            {reconcile.isPending
              ? L("App::WeComReconcile:Running")
              : L(result ? "App::Reconcile:Replace" : "App::WeComReconcile:Start")}
          </Button>
        </div>
      </form>
      {saved.isPending ? <Skeleton className="h-40 w-full" /> : null}
      {result ? (
        <SavedLine
          savedAtUtc={result.savedAtUtc}
          savedBy={result.savedByName}
          files={result.fileName}
          refreshing={saved.isFetching}
          onRefresh={() => void saved.refetch()}
        />
      ) : null}
      {result ? <ReconcileResult result={result} /> : null}
    </div>
  );
}

function ReconcileResult({ result }: { result: Result }) {
  const L = useLocalization();
  const timeZone = useTenantTimeZone();
  const columns = result.columns ?? [];
  const rows = useMemo(
    () =>
      diffRows(
        result.people ?? [],
        columns.map((c) => c.key ?? ""),
      ),
    [result, columns],
  );
  const presumed = (result.people ?? []).filter((p) => isPresumedPresent(p.settlementMode)).length;
  const [tab, setTab] = useState("diff");
  const [column, setColumn] = useState(ALL);
  const openColumn = (key: string) => {
    setColumn(key);
    setTab("diff");
  };

  return (
    <div className="space-y-4">
      <p className="text-sm text-muted-foreground">
        {L(
          "App::WeComReconcile:Source",
          result.fileName ?? "",
          result.reportPeople ?? 0,
          formatInstant(result.summarizedAtUtc, timeZone),
        )}
      </p>
      {result.summaryOutdated ? (
        <Alert>
          <TriangleAlert width={16} height={16} />
          <AlertDescription>{L("App::WeComReconcile:Outdated")}</AlertDescription>
        </Alert>
      ) : null}

      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-5">
        <Stat label={L("App::WeComReconcile:Agree")} value={result.agreePeople} />
        <Stat label={L("App::WeComReconcile:Differ")} value={result.differPeople} status="warning" />
        <Stat
          label={L("App::WeComReconcile:NotCompared")}
          value={result.notComparedPeople}
          hint={L("App::WeComReconcile:NotComparedHint")}
        />
        <Stat label={L("App::WeComReconcile:OnlyInWeCom")} value={result.onlyInWeCom?.length} />
        <Stat label={L("App::WeComReconcile:OnlyInHrc")} value={result.onlyInHrc?.length} />
      </div>
      {presumed > 0 ? (
        <p className="text-sm text-muted-foreground">{L("App::WeComReconcile:PresumedNote", presumed)}</p>
      ) : null}
      {(result.unknownColumns ?? []).length > 0 ? (
        <Alert>
          <TriangleAlert width={16} height={16} />
          <AlertDescription>
            {L("App::WeComReconcile:UnknownColumns", (result.unknownColumns ?? []).join("、"))}
          </AlertDescription>
        </Alert>
      ) : null}

      <Tabs value={tab} onValueChange={setTab}>
        <TabsList className="h-auto flex-wrap">
          <TabsTrigger value="diff" className="gap-1.5">
            {L("App::WeComReconcile:DiffTab")}
            <StatusBadge status={rows.length > 0 ? "warning" : "success"} className="tabular-nums">
              {rows.length}
            </StatusBadge>
          </TabsTrigger>
          <TabsTrigger value="columns">{L("App::WeComReconcile:ColumnsTab")}</TabsTrigger>
          <TabsTrigger value="only-wecom">{L("App::WeComReconcile:OnlyInWeCom")}</TabsTrigger>
          <TabsTrigger value="only-hrc">{L("App::WeComReconcile:OnlyInHrc")}</TabsTrigger>
        </TabsList>
        <TabsContent value="diff">
          <DiffTable
            code={result.periodCode ?? ""}
            rows={rows}
            columns={columns}
            column={column}
            onColumn={setColumn}
          />
        </TabsContent>
        <TabsContent value="columns">
          <ColumnTable columns={columns} onOpen={openColumn} />
          {(result.notComparedColumns ?? []).length > 0 ? (
            <p className="mt-3 text-sm text-muted-foreground">
              {L("App::WeComReconcile:SkippedColumns", (result.notComparedColumns ?? []).join("、"))}
            </p>
          ) : null}
        </TabsContent>
        <TabsContent value="only-wecom">
          <WhoTable rows={result.onlyInWeCom ?? []} empty={L("App::WeComReconcile:OnlyInWeComEmpty")} />
        </TabsContent>
        <TabsContent value="only-hrc">
          <WhoTable rows={result.onlyInHrc ?? []} empty={L("App::WeComReconcile:OnlyInHrcEmpty")} />
        </TabsContent>
      </Tabs>
    </div>
  );
}

function Stat(props: { label: string; value: number | undefined; status?: "warning"; hint?: string }) {
  return (
    <Card className="gap-2 py-4">
      <CardHeader className="px-4">
        <CardDescription>{props.label}</CardDescription>
      </CardHeader>
      <CardContent className="space-y-1 px-4">
        <p
          className={
            props.status && (props.value ?? 0) > 0
              ? "text-2xl tabular-nums text-status-warning"
              : "text-2xl tabular-nums"
          }
        >
          {props.value ?? 0}
        </p>
        {props.hint ? <p className="text-xs text-muted-foreground">{props.hint}</p> : null}
      </CardContent>
    </Card>
  );
}

/** 整份结果一次拿全，这里按页切给表格：分页脚注与真实行数一致。 */
function localList<T>(rows: T[]) {
  return function useLocalList(params: ListParams) {
    const skip = Number(params.SkipCount ?? 0);
    const take = Number(params.MaxResultCount ?? rows.length);
    return {
      isPending: false,
      isFetching: false,
      isError: false,
      data: { items: rows.slice(skip, skip + take), totalCount: rows.length },
    };
  };
}

function useLocalTable<T extends { id?: string }>(rows: T[], key: string, columns: TableColumnDef<T>[]) {
  const service = useMemo(
    () =>
      createCrudService({
        useList: localList(rows),
        listKey: () => ["wecom-reconcile", key],
        policy: AttendancePermissions.Periods.Default,
        supportsFilter: false,
      }),
    [rows, key],
  );
  return useAbpTable(service, { defaultPageSize: 50, columns });
}

function ValueCell(props: { text: string; hours?: number | null }) {
  const L = useLocalization();
  return (
    <span className="tabular-nums">
      {props.text}
      {props.hours != null ? (
        <span className="ml-1 text-muted-foreground">{L("App::WeComReconcile:Hours", formatNumber(props.hours))}</span>
      ) : null}
    </span>
  );
}

function TheirCell({ row }: { row: DiffRow }) {
  const L = useLocalization();
  if (row.cell.status === CELL_STATUS.Unreadable)
    return <StatusBadge status="warning">{L("App::WeComReconcile:Unreadable", row.cell.theirText ?? "")}</StatusBadge>;
  return <ValueCell text={row.cell.theirText || L("App::WeComReconcile:Blank")} hours={row.cell.theirHours} />;
}

function PersonCell(props: { code: string; row: { employeeId?: string | null; name?: string | null } }) {
  if (!props.row.employeeId) return <span>{props.row.name}</span>;
  return (
    <EmployeePeriodLink code={props.code} employeeId={props.row.employeeId} name={props.row.name} fill>
      {props.row.name}
    </EmployeePeriodLink>
  );
}

const diffCol = createAbpColumns<DiffRow>();

function diffColumns(code: string): TableColumnDef<DiffRow>[] {
  return [
    diffCol.display({
      id: "account",
      header: columnHeader("App::WeComReconcile:Account"),
      cell: ({ row }) => row.original.account,
    }),
    diffCol.display({
      id: "name",
      header: columnHeader("App::WeComReconcile:Name"),
      meta: CELL_TRIGGER_META,
      cell: ({ row }) => <PersonCell code={code} row={row.original} />,
    }),
    diffCol.display({
      id: "department",
      header: columnHeader("App::WeComReconcile:Department"),
      cell: ({ row }) => row.original.department,
    }),
    diffCol.display({
      id: "column",
      header: columnHeader("App::WeComReconcile:Column"),
      cell: ({ row }) => `${row.original.cell.column}（${row.original.cell.unit}）`,
    }),
    diffCol.display({
      id: "theirs",
      header: columnHeader("App::WeComReconcile:Theirs"),
      meta: { align: "right" },
      cell: ({ row }) => <TheirCell row={row.original} />,
    }),
    diffCol.display({
      id: "ours",
      header: columnHeader("App::WeComReconcile:Ours"),
      meta: { align: "right" },
      cell: ({ row }) => <ValueCell text={formatNumber(row.original.cell.ours)} hours={row.original.cell.ourHours} />,
    }),
    diffCol.display({
      id: "gap",
      header: columnHeader("App::WeComReconcile:Gap"),
      meta: { align: "right" },
      cell: ({ row }) =>
        row.original.gap == null ? null : (
          <span className="tabular-nums">
            {row.original.gap > 0 ? `+${formatNumber(row.original.gap)}` : formatNumber(row.original.gap)}
          </span>
        ),
    }),
  ];
}

function DiffTable(props: {
  code: string;
  rows: DiffRow[];
  columns: ColumnSummary[];
  column: string;
  onColumn: (key: string) => void;
}) {
  const L = useLocalization();
  const filtered = useMemo(
    () => (props.column === ALL ? props.rows : props.rows.filter((r) => r.cell.column === props.column)),
    [props.rows, props.column],
  );
  const columns = useMemo(() => diffColumns(props.code), [props.code]);
  const t = useLocalTable(filtered, `diff-${props.column}`, columns);
  return (
    <t.Table empty={L("App::WeComReconcile:DiffEmpty")}>
      <t.Toolbar>
        <Select value={props.column} onValueChange={props.onColumn}>
          <SelectTrigger className="w-48" aria-label={L("App::WeComReconcile:Column")}>
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value={ALL}>{L("App::WeComReconcile:AllColumns")}</SelectItem>
            {props.columns
              .filter((c) => (c.differ ?? 0) > 0)
              .map((c) => (
                <SelectItem key={c.key} value={c.key ?? ""}>
                  {L("App::WeComReconcile:ColumnOption", c.key ?? "", c.differ ?? 0)}
                </SelectItem>
              ))}
          </SelectContent>
        </Select>
      </t.Toolbar>
    </t.Table>
  );
}

type ColumnRow = ColumnSummary & { id?: string };
const columnCol = createAbpColumns<ColumnRow>();

function columnColumns(onOpen: (key: string) => void): TableColumnDef<ColumnRow>[] {
  const count = (n: number | undefined) => <span className="tabular-nums">{n ?? 0}</span>;
  return [
    columnCol.display({
      id: "key",
      header: columnHeader("App::WeComReconcile:Column"),
      cell: ({ row }) =>
        (row.original.differ ?? 0) > 0 ? (
          <button
            type="button"
            className="text-left underline-offset-4 hover:underline"
            onClick={() => onOpen(row.original.key ?? "")}
          >
            {row.original.key}（{row.original.unit}）
          </button>
        ) : (
          <span>
            {row.original.key}（{row.original.unit}）
          </span>
        ),
    }),
    columnCol.display({
      id: "agree",
      header: columnHeader("App::WeComReconcile:Agree"),
      meta: { align: "right" },
      cell: ({ row }) => count(row.original.agree),
    }),
    columnCol.display({
      id: "differ",
      header: columnHeader("App::WeComReconcile:Differ"),
      meta: { align: "right" },
      cell: ({ row }) =>
        (row.original.differ ?? 0) > 0 ? (
          <StatusBadge status="warning" className="tabular-nums">
            {row.original.differ}
          </StatusBadge>
        ) : (
          count(0)
        ),
    }),
    columnCol.display({
      id: "notCompared",
      header: columnHeader("App::WeComReconcile:NotCompared"),
      meta: { align: "right" },
      cell: ({ row }) => count(row.original.notCompared),
    }),
    columnCol.display({
      id: "theirsTotal",
      header: columnHeader("App::WeComReconcile:TheirsTotal"),
      meta: { align: "right" },
      cell: ({ row }) => <span className="tabular-nums">{formatNumber(row.original.theirsTotal)}</span>,
    }),
    columnCol.display({
      id: "oursTotal",
      header: columnHeader("App::WeComReconcile:OursTotal"),
      meta: { align: "right" },
      cell: ({ row }) => <span className="tabular-nums">{formatNumber(row.original.oursTotal)}</span>,
    }),
  ];
}

function ColumnTable(props: { columns: ColumnSummary[]; onOpen: (key: string) => void }) {
  const L = useLocalization();
  const rows = useMemo(() => props.columns.map((c): ColumnRow => ({ ...c, id: c.key ?? "" })), [props.columns]);
  const { onOpen } = props;
  const columns = useMemo(() => columnColumns(onOpen), [onOpen]);
  const t = useLocalTable(rows, "columns", columns);
  return <t.Table empty={L("App::WeComReconcile:DiffEmpty")} />;
}

type WhoRow = Who & { id?: string };
const whoCol = createAbpColumns<WhoRow>();
const whoColumns: TableColumnDef<WhoRow>[] = [
  whoCol.display({
    id: "account",
    header: columnHeader("App::WeComReconcile:Account"),
    cell: ({ row }) => row.original.account ?? "—",
  }),
  whoCol.display({
    id: "name",
    header: columnHeader("App::WeComReconcile:Name"),
    cell: ({ row }) => row.original.name,
  }),
  whoCol.display({
    id: "department",
    header: columnHeader("App::WeComReconcile:Department"),
    cell: ({ row }) => row.original.department,
  }),
];

function WhoTable(props: { rows: Who[]; empty: string }) {
  const rows = useMemo(
    () =>
      props.rows.map(
        (w, i): WhoRow => ({
          ...w,
          id: `${w.account ?? w.employeeId ?? "x"}-${i}`,
        }),
      ),
    [props.rows],
  );
  const t = useLocalTable(rows, `who-${props.empty}`, whoColumns);
  return <t.Table empty={props.empty} />;
}
