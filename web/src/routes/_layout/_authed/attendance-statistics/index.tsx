import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router";
import { Download } from "lucide-react";
import { useMemo, useState } from "react";
import { z } from "zod";
import { useGetApiAttendancePeriods } from "@/api/endpoints/period/period";
import { useGetApiAttendancePeriodsCodeEmployeesEmployeeId } from "@/api/endpoints/period-summary/period-summary";
import { useGetApiAttendanceStatistics } from "@/api/endpoints/attendance-statistics/attendance-statistics";
import type {
  JcStackAttendanceSettlementStatisticsDepartmentDto as DepartmentDto,
  JcStackAttendanceSettlementStatisticsMonthDto as MonthDto,
  JcStackAttendanceSettlementStatisticsPersonDto as PersonDto,
} from "@/api/models";
import { requirePermission } from "@/auth";
import type { AbpTableSource } from "@/components/abp/crud/abp-table-source";
import type { ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { attendanceStatisticsExportUrl } from "@/components/attendance/download";
import { CELL_TRIGGER_META } from "@/components/attendance/cell-trigger";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from "@/components/ui/sheet";
import { Skeleton } from "@/components/ui/skeleton";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { tenantTimeZone } from "@/components/attendance/tenant-time-zone";
import { todayIso } from "@/components/attendance/time";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import {
  dayLines,
  lateDelta,
  parseLateLine,
  periodState,
  pickDefaultPeriod,
  sortRows,
} from "@/routes/_layout/_authed/attendance-statistics/-statistics";
import { PAY_TYPE_KEYS } from "@/routes/_layout/_authed/employees/-employee-form";
import { EmployeePeriodLink } from "@/routes/_layout/_authed/periods/-employee-period-popup";
import { sortPeriodsByDateFromDesc } from "@/routes/_layout/_authed/periods/-periods";

/** 只读统计：周期查看权限即可；导出另要导出权限。数字全部取自周期汇总，与月报同一来源。 */
export const Route = createFileRoute("/_layout/_authed/attendance-statistics/")({
  validateSearch: z.object({
    period: z.string().optional(),
    // 手敲或转发的链接里值不对时回到单月，不报错
    months: z.union([z.literal(1), z.literal(3)]).optional().catch(undefined),
    department: z.string().optional(),
  }),
  beforeLoad: requirePermission(AttendancePermissions.Periods.Default),
  // 「今天」在 loader 里算，免得服务端与客户端渲染出不同的默认周期
  loader: ({ context }) => ({ today: todayIso(tenantTimeZone(context.appState.config)) }),
  component: AttendanceStatisticsPage,
});

const ALL = "__all__";

function AttendanceStatisticsPage() {
  const L = useLocalization();
  const search = Route.useSearch();
  const { today } = Route.useLoaderData();
  const navigate = useNavigate({ from: Route.fullPath });
  const periods = useGetApiAttendancePeriods({}, { query: {} });
  const summarized = useMemo(
    () => sortPeriodsByDateFromDesc(periods.data?.items ?? []).filter((p) => p.code && p.summarizedAtUtc),
    [periods.data],
  );
  const code = search.period ?? pickDefaultPeriod(summarized, today)?.code ?? undefined;
  const months = search.months ?? 1;
  const department = search.department || undefined;
  const update = (patch: Partial<typeof search>) =>
    navigate({ search: (prev) => ({ ...prev, period: code, ...patch }), replace: true });

  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-start justify-between gap-4">
        <h1 className="text-2xl font-normal">{L("App::AttendanceStatistics:Title")}</h1>
        {code ? (
          <PermissionGuard policy={AttendancePermissions.Periods.Export}>
            <Button asChild>
              <a href={attendanceStatisticsExportUrl(code, months, department)}>
                <Download width={14} height={14} />
                {L("App::AttendanceStatistics:Export")}
              </a>
            </Button>
          </PermissionGuard>
        ) : null}
      </div>
      <div className="flex flex-wrap items-center gap-3">
        <Select value={code ?? ""} onValueChange={(period) => update({ period })}>
          <SelectTrigger className="w-40" aria-label={L("App::Reconcile:Period")}>
            <SelectValue placeholder={L("App::Reconcile:PickPeriod")} />
          </SelectTrigger>
          <SelectContent>
            {summarized.map((p) => (
              <SelectItem key={p.code} value={p.code ?? ""}>
                {p.code}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <ToggleGroup
          type="single"
          variant="outline"
          size="sm"
          value={String(months)}
          onValueChange={(value) => value && update({ months: value === "3" ? 3 : 1 })}
        >
          <ToggleGroupItem value="1">{L("App::AttendanceStatistics:OneMonth")}</ToggleGroupItem>
          <ToggleGroupItem value="3">{L("App::AttendanceStatistics:ThreeMonths")}</ToggleGroupItem>
        </ToggleGroup>
      </div>
      {periods.isPending ? <Skeleton className="h-40 w-full" /> : null}
      {!periods.isPending && !code ? (
        <p className="text-sm text-muted-foreground">{L("App::AttendanceStatistics:NoPeriod")}</p>
      ) : null}
      {code ? (
        <Statistics
          code={code}
          months={months}
          department={department}
          onDepartment={(value) => update({ department: value })}
        />
      ) : null}
    </section>
  );
}

function Statistics(props: {
  code: string;
  months: number;
  department: string | undefined;
  onDepartment: (department: string | undefined) => void;
}) {
  const L = useLocalization();
  const query = useGetApiAttendanceStatistics({
    Code: props.code,
    Months: props.months,
    Department: props.department,
  });
  const [person, setPerson] = useState<PersonDto | null>(null);
  const [lateLine, setLateLine] = useState("");
  const line = parseLateLine(lateLine);

  if (query.isPending) return <Skeleton className="h-60 w-full" />;
  if (!query.data) return null;
  const data = query.data;
  const monthList = data.months ?? [];

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center gap-3">
        <Select
          value={props.department ?? ALL}
          onValueChange={(value) => props.onDepartment(value === ALL ? undefined : value)}
        >
          <SelectTrigger className="w-56" aria-label={L("App::AttendanceStatistics:Department")}>
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value={ALL}>{L("App::AttendanceStatistics:AllDepartments")}</SelectItem>
            {(data.departmentOptions ?? []).map((d) => (
              <SelectItem key={d} value={d}>
                {d}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <MonthStatus months={monthList} code={props.code} />
      </div>
      <p className="text-xs text-muted-foreground">{L("App::AttendanceStatistics:RateNote")}</p>

      <Tabs defaultValue="people">
        <TabsList>
          <TabsTrigger value="people">{L("App::AttendanceStatistics:PeopleTab")}</TabsTrigger>
          <TabsTrigger value="departments">{L("App::AttendanceStatistics:DepartmentsTab")}</TabsTrigger>
        </TabsList>
        <TabsContent value="people">
          <PeopleTable
            rows={data.people ?? []}
            months={props.months}
            line={line}
            lateLine={lateLine}
            onLateLine={setLateLine}
            onOpen={setPerson}
          />
        </TabsContent>
        <TabsContent value="departments">
          <DepartmentTable rows={data.departments ?? []} months={props.months} />
        </TabsContent>
      </Tabs>
      <PersonSheet person={person} months={monthList} onClose={() => setPerson(null)} />
    </div>
  );
}

/** 所选月份的状态：正式（全部封账）、暂估（还有没封账的月，写明未复核人数与天数）、缺数（有月份没汇总）。 */
function MonthStatus(props: { months: MonthDto[]; code: string }) {
  const L = useLocalization();
  const state = periodState(props.months);
  if (state.kind === "formal") return <StatusBadge status="success">{L("App::AttendanceStatistics:Formal")}</StatusBadge>;
  if (state.kind === "estimate")
    return (
      <span className="flex items-center gap-2 text-sm text-muted-foreground">
        <StatusBadge status="warning">{L("App::AttendanceStatistics:Estimate")}</StatusBadge>
        {L("App::AttendanceStatistics:EstimateDetail", state.employees, state.days)}
        {state.asOf ? <span>{L("App::AttendanceStatistics:AsOf", state.asOf)}</span> : null}
      </span>
    );
  return (
    <span className="flex items-center gap-2 text-sm text-muted-foreground">
      <StatusBadge status="warning">{L("App::AttendanceStatistics:NotSummarized")}</StatusBadge>
      {L("App::AttendanceStatistics:MissingDetail", state.codes.filter(Boolean).join("、"))}
      <Link to="/periods/$code" params={{ code: props.code }} className="underline-offset-4 hover:underline">
        {L("App::BackToWorkbench")}
      </Link>
    </span>
  );
}

const percent = (rate: number | null | undefined) => (rate == null ? "—" : `${(rate * 100).toFixed(1)}%`);
const num = (n: number | null | undefined) => String(Math.round((n ?? 0) * 10) / 10);

/** 整份结果一次拿全，排序与分页都在这里做：分页脚注与真实行数一致。 */
function localSource<T extends { id?: string; name?: string | null }>(rows: T[], fallback: string) {
  return function useLocalSource(params: ListParams): AbpTableSource<T> {
    const sorted = sortRows(rows, params.Sorting as string | undefined, fallback);
    const skip = Number(params.SkipCount ?? 0);
    const take = Number(params.MaxResultCount ?? sorted.length);
    return {
      listQuery: {
        isPending: false,
        isFetching: false,
        isError: false,
        data: { items: sorted.slice(skip, skip + take), totalCount: sorted.length },
      },
      pageCount: Math.max(Math.ceil(sorted.length / take), 1),
      totalCount: sorted.length,
      can: { create: false, update: false, delete: false },
      supportsFilter: false,
    };
  };
}

type PersonRow = PersonDto & { id?: string };

const personCol = createAbpColumns<PersonRow>();

type NumberKey = "rate" | "lateCount" | "lateMinutes" | "earlyLeaveCount" | "missingCount" | "absentDays";

/** 可排序的数字列：排序要求列上有 accessor，列 id 即排序字段名。 */
function numberColumn(key: NumberKey, label: string, format: (n: number | null | undefined) => string): TableColumnDef<PersonRow> {
  return {
    accessorKey: key,
    header: columnHeader(label),
    meta: { align: "right" },
    enableSorting: true,
    cell: ({ row }) => <span className="tabular-nums">{format(row.original[key])}</span>,
  };
}

function personColumns(open: (p: PersonDto) => void): TableColumnDef<PersonRow>[] {
  return [
    {
      accessorKey: "name",
      header: columnHeader("App::AttendanceStatistics:Name"),
      meta: CELL_TRIGGER_META,
      enableSorting: true,
      cell: ({ row }) => (
        <button
          type="button"
          data-cell-trigger=""
          className="text-left underline-offset-4 hover:underline"
          onClick={() => open(row.original)}
        >
          {row.original.name}
        </button>
      ),
    },
    personCol.text("weComAccount", "App::AttendanceStatistics:Account", { enableSorting: false }),
    personCol.text("department", "App::AttendanceStatistics:Department", { enableSorting: true }),
    personCol.enum("payType", "App::AttendanceStatistics:PayType", { map: PAY_TYPE_KEYS, enableSorting: true }),
    numberColumn("rate", "App::AttendanceStatistics:Rate", percent),
    numberColumn("lateCount", "App::AttendanceStatistics:LateCount", num),
    personCol.display({
      id: "trend",
      header: columnHeader("App::AttendanceStatistics:LateTrend"),
      cell: ({ row }) => <LateBars values={row.original.lateByMonth ?? []} />,
    }),
    numberColumn("lateMinutes", "App::AttendanceStatistics:LateMinutes", num),
    numberColumn("earlyLeaveCount", "App::AttendanceStatistics:EarlyLeave", num),
    numberColumn("missingCount", "App::AttendanceStatistics:Missing", num),
    numberColumn("absentDays", "App::AttendanceStatistics:AbsentDays", num),
  ];
}

function PeopleTable(props: {
  rows: PersonDto[];
  months: number;
  line: number | null;
  lateLine: string;
  onLateLine: (text: string) => void;
  onOpen: (p: PersonDto) => void;
}) {
  const L = useLocalization();
  const { onOpen } = props;
  const source = useMemo(() => localSource<PersonRow>(props.rows.map((p) => ({ ...p, id: p.employeeId })), "lateCount desc"), [props.rows]);
  const columns = useMemo(() => personColumns(onOpen), [onOpen]);
  const t = useAbpTable(source, { defaultPageSize: 50, columns });
  const line = props.line;
  return (
    <t.Table
      empty={L("App::AttendanceStatistics:Empty")}
      rowProps={(row) => (line != null && (row.lateCount ?? 0) >= line ? { className: "bg-status-warning/10" } : {})}
    >
      <t.Toolbar>
        <label className="flex items-center gap-2 text-sm text-muted-foreground">
          {L("App::AttendanceStatistics:MarkLate")}
          <Input
            inputMode="numeric"
            className="h-8 w-16"
            value={props.lateLine}
            onChange={(event) => props.onLateLine(event.target.value)}
          />
          {L("App::AttendanceStatistics:MarkLateUnit")}
        </label>
      </t.Toolbar>
    </t.Table>
  );
}

/** 近几个月迟到次数的小柱，按本人这几个月的最多次数缩放，最近一个月颜色最深。
 *  0 次留一道底线，缺月（当时还没汇总或不在职）空着不画，两者才分得开。 */
function LateBars({ values }: { values: (number | null)[] }) {
  const L = useLocalization();
  if (values.length === 0) return null;
  const max = Math.max(1, ...values.map((v) => v ?? 0));
  const title = L("App::AttendanceStatistics:LateTrendTitle", values.map((v) => (v == null ? "—" : String(v))).join(" → "));
  return (
    <span role="img" aria-label={title} title={title} className="inline-flex h-[18px] items-end gap-0.5 align-middle">
      {values.map((v, i) => (
        <span
          // biome-ignore lint/suspicious/noArrayIndexKey: 月份顺序固定
          key={i}
          className={cn("block w-1.5 rounded-[1px]", i < values.length - 1 && "opacity-75")}
          style={v == null ? undefined : { height: Math.max(2, (v / max) * 18), background: "var(--series-1)" }}
        />
      ))}
    </span>
  );
}

type DepartmentRow = DepartmentDto & { id?: string; name?: string | null };

const deptCol = createAbpColumns<DepartmentRow>();

function departmentColumns(months: number): TableColumnDef<DepartmentRow>[] {
  return [
    deptCol.display({
      id: "department",
      header: columnHeader("App::AttendanceStatistics:Department"),
      cell: ({ row }) => (row.original.isTotal ? <TotalLabel /> : (row.original.department ?? "—")),
    }),
    deptCol.display({
      id: "headcount",
      header: columnHeader("App::AttendanceStatistics:Headcount"),
      meta: { align: "right" },
      cell: ({ row }) => <span className="tabular-nums">{row.original.headcount ?? 0}</span>,
    }),
    deptCol.display({
      id: "rate",
      header: columnHeader("App::AttendanceStatistics:Rate"),
      meta: { align: "right" },
      cell: ({ row }) => <span className="tabular-nums">{percent(row.original.rate)}</span>,
    }),
    deptCol.display({
      id: "late",
      header: columnHeader("App::AttendanceStatistics:LateCount"),
      meta: { align: "right" },
      cell: ({ row }) => <LateCell row={row.original} months={months} />,
    }),
    deptCol.display({
      id: "lateEmployees",
      header: columnHeader("App::AttendanceStatistics:LateEmployees"),
      meta: { align: "right" },
      cell: ({ row }) => <span className="tabular-nums">{row.original.lateEmployees ?? 0}</span>,
    }),
    deptCol.display({
      id: "early",
      header: columnHeader("App::AttendanceStatistics:EarlyLeave"),
      meta: { align: "right" },
      cell: ({ row }) => <span className="tabular-nums">{row.original.earlyLeaveCount ?? 0}</span>,
    }),
    deptCol.display({
      id: "missing",
      header: columnHeader("App::AttendanceStatistics:Missing"),
      meta: { align: "right" },
      cell: ({ row }) => <span className="tabular-nums">{row.original.missingCount ?? 0}</span>,
    }),
    deptCol.display({
      id: "absent",
      header: columnHeader("App::AttendanceStatistics:AbsentDays"),
      meta: { align: "right" },
      cell: ({ row }) => <span className="tabular-nums">{num(row.original.absentDays)}</span>,
    }),
  ];
}

function TotalLabel() {
  const L = useLocalization();
  return <>{L("App::AttendanceStatistics:Total")}</>;
}

function LateCell({ row, months }: { row: DepartmentDto; months: number }) {
  const L = useLocalization();
  const current = row.lateCount ?? 0;
  const delta = months === 1 ? lateDelta(current, row.previousLateCount) : null;
  return (
    <span className="tabular-nums">
      {current}
      {delta != null ? (
        <span className="ml-1 text-xs text-muted-foreground" title={L("App::AttendanceStatistics:VsPrevious")}>
          {delta > 0 ? `+${delta}` : delta === 0 ? "±0" : String(delta)}
        </span>
      ) : null}
    </span>
  );
}

function DepartmentTable(props: { rows: DepartmentDto[]; months: number }) {
  const L = useLocalization();
  // 后端已按部门名排好、合计行在最后；这里不再排序，保持合计行压底
  const rows = useMemo<DepartmentRow[]>(
    () => props.rows.map((d, i) => ({ ...d, id: d.isTotal ? "__total__" : `${i}:${d.department ?? ""}` })),
    [props.rows],
  );
  const source = useMemo(() => fixedSource(rows), [rows]);
  const columns = useMemo(() => departmentColumns(props.months), [props.months]);
  const t = useAbpTable(source, { defaultPageSize: 100, columns });
  return (
    <t.Table
      empty={L("App::AttendanceStatistics:Empty")}
      rowProps={(row) => (row.isTotal ? { className: "font-medium" } : {})}
    />
  );
}

function fixedSource<T extends { id?: string }>(rows: T[]) {
  return function useFixedSource(params: ListParams): AbpTableSource<T> {
    const skip = Number(params.SkipCount ?? 0);
    const take = Number(params.MaxResultCount ?? rows.length);
    return {
      listQuery: {
        isPending: false,
        isFetching: false,
        isError: false,
        data: { items: rows.slice(skip, skip + take), totalCount: rows.length },
      },
      pageCount: Math.max(Math.ceil(rows.length / take), 1),
      totalCount: rows.length,
      can: { create: false, update: false, delete: false },
      supportsFilter: false,
    };
  };
}

/** 个人逐天异常：每个所选月一节，仍算的照列，已被纠正、补卡、请假抵掉的划掉。 */
function PersonSheet(props: { person: PersonDto | null; months: MonthDto[]; onClose: () => void }) {
  const L = useLocalization();
  const person = props.person;
  const codes = props.months
    .filter((m) => m.selected && m.code && m.summarizedAtUtc)
    .map((m) => m.code as string)
    .reverse();
  return (
    <Sheet open={person != null} onOpenChange={(open) => !open && props.onClose()}>
      <SheetContent className="w-full overflow-y-auto sm:max-w-lg">
        <SheetHeader>
          <SheetTitle>{person?.name}</SheetTitle>
          <SheetDescription>
            {[person?.weComAccount, person?.department].filter(Boolean).join(" · ")}
          </SheetDescription>
        </SheetHeader>
        {person?.employeeId ? (
          <div className="space-y-6 px-4 pb-6">
            {codes.map((code) => (
              <PersonMonth key={code} code={code} employeeId={person.employeeId as string} name={person.name} />
            ))}
            <p className="text-xs text-muted-foreground">{L("App::AttendanceStatistics:ExcusedNote")}</p>
          </div>
        ) : null}
      </SheetContent>
    </Sheet>
  );
}

function PersonMonth(props: { code: string; employeeId: string; name?: string | null }) {
  const L = useLocalization();
  const query = useGetApiAttendancePeriodsCodeEmployeesEmployeeId(props.code, props.employeeId);
  const lines = useMemo(() => dayLines(query.data?.days ?? []), [query.data]);
  return (
    <div className="space-y-2">
      <h3 className="text-sm font-medium">{props.code}</h3>
      {query.isPending ? <Skeleton className="h-16 w-full" /> : null}
      {!query.isPending && lines.length === 0 ? (
        <p className="text-sm text-muted-foreground">{L("App::AttendanceStatistics:NoIssues")}</p>
      ) : null}
      <ul className="divide-y divide-border text-sm">
        {lines.map((line) => (
          <li key={`${line.date}-${line.excused}`} className="flex items-center justify-between gap-3 py-1.5">
            <EmployeePeriodLink code={props.code} employeeId={props.employeeId} name={props.name} date={line.date} className="tabular-nums">
              {line.date}
            </EmployeePeriodLink>
            <span className={cn("flex-1 text-right", line.excused && "text-muted-foreground line-through")}>
              {line.keys.map((k) => L(k)).join("、")}
            </span>
            {line.excused ? (
              <span className="text-xs text-muted-foreground">
                {L(line.corrected ? "App::AttendanceStatistics:ExcusedByCorrection" : "App::AttendanceStatistics:Excused")}
              </span>
            ) : null}
          </li>
        ))}
      </ul>
    </div>
  );
}
