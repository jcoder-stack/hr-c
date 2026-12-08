import { PermissionGuard, useLocalization } from "@jcoder-stack/abp-react/react";
import { keepPreviousData } from "@tanstack/react-query";
import { ChevronDown, ChevronRight, Download } from "lucide-react";
import { createContext, useCallback, useContext, useEffect, useMemo, useState } from "react";
import {
  getGetApiAttendanceOvertimeMachineQueryKey,
  useGetApiAttendanceOvertimeMachine,
  useGetApiAttendanceOvertimeMachineEmployeesEmployeeId,
  useGetApiAttendanceOvertimeMachineOptions,
  useGetApiAttendanceOvertimeMachineRules,
  useGetApiAttendanceOvertimeMachineTarget,
} from "@/api/endpoints/overtime-machine/overtime-machine";
import type {
  GetApiAttendanceOvertimeMachineParams,
  JcStackAttendanceOvertimeMachineOvertimeMachineRowDto as RowDto,
} from "@/api/models";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import { overtimeMachineExportUrl } from "@/components/attendance/download";
import { type LookupOption, toOptions } from "@/components/attendance/lookups";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { AttendancePermissions } from "@/permissions";
import { hours, projectedHours, trendText } from "@/routes/_layout/_authed/flexible-hours/-overtime-machine";
import {
  MachineDayTable,
  MachineEmployeeLink,
  NoRulesAlert,
  useMachinePeriod,
} from "@/routes/_layout/_authed/flexible-hours/-overtime-machine-parts";
import { LoadFailed } from "@/routes/_layout/_authed/periods/$code/frontline/-load-failed";

/** DTO 没有 `id`，补员工 Id 当行键，翻页与展开都认它。 */
type Row = RowDto & { id?: string };

interface Range {
  from: string;
  to: string;
}

const PREVIOUS = { query: { placeholderData: keepPreviousData } };

/** 「有异常」「是否达到」是三态字符串筛选；没有可比的目标时达标的筛选框不出现，留着的值也不发。 */
function toParams(params: Record<string, unknown>, range: Range, hasTarget: boolean): GetApiAttendanceOvertimeMachineParams {
  const text = (key: string) => {
    const value = params[key];
    return typeof value === "string" && value !== "" ? value : undefined;
  };
  const flag = (key: string) => {
    const value = text(key);
    return value === undefined ? undefined : value === "1";
  };
  const below = (key: string) => {
    const value = params[key];
    return typeof value === "number" && Number.isFinite(value) ? value : undefined;
  };
  return {
    From: range.from,
    To: range.to,
    DepartmentId: text("DepartmentId"),
    AttendanceGroupId: text("AttendanceGroupId"),
    HasIssue: flag("HasIssue"),
    Valid1Reached: hasTarget ? flag("Valid1Reached") : undefined,
    Valid2Reached: hasTarget ? flag("Valid2Reached") : undefined,
    TrendReached: hasTarget ? flag("TrendReached") : undefined,
    Valid1HoursBelow: below("Valid1HoursBelow"),
    Valid2HoursBelow: below("Valid2HoursBelow"),
    Filter: text("Filter"),
    Sorting: text("Sorting"),
    SkipCount: Number(params.SkipCount ?? 0),
    MaxResultCount: Number(params.MaxResultCount ?? 0),
  };
}

function createListHook(range: Range, hasTarget: boolean) {
  return function useOvertimeMachineList(params: ListParams) {
    const query = useGetApiAttendanceOvertimeMachine(toParams(params, range, hasTarget), PREVIOUS);
    const items = useMemo<Row[]>(
      () => (query.data?.items ?? []).map((row) => ({ ...row, id: row.employeeId })),
      [query.data],
    );
    return { ...query, data: { items, totalCount: query.data?.totalCount ?? 0 } };
  };
}

/** 列定义在模块级，展开状态由单元格从这里取。 */
const OpenRowsContext = createContext<{ open: ReadonlySet<string>; toggle: (id: string) => void }>({
  open: new Set(),
  toggle: () => {},
});

function EmployeeCell({ row }: { row: Row }) {
  const L = useLocalization();
  const { open, toggle } = useContext(OpenRowsContext);
  const period = useMachinePeriod();
  const id = row.employeeId ?? "";
  const isOpen = open.has(id);
  const Icon = isOpen ? ChevronDown : ChevronRight;
  return (
    <span className="inline-flex items-center gap-1">
      <Button
        type="button"
        variant="ghost"
        size="icon-sm"
        aria-expanded={isOpen}
        aria-label={L(isOpen ? "App::OvertimeMachine:CollapseRow" : "App::OvertimeMachine:ExpandRow", row.name ?? "")}
        onClick={() => toggle(id)}
      >
        <Icon width={14} height={14} aria-hidden className="text-muted-foreground" />
      </Button>
      <MachineEmployeeLink employeeId={row.employeeId} name={row.name} account={row.weComAccount} period={period} />
    </span>
  );
}

const col = createAbpColumns<Row>();

const numberColumn = (
  key: "overtimeDays" | "workdayMinutes" | "restDayMinutes" | "thresholdTotalMinutes" | "totalMinutes" | "issueDays" | "noRuleDays",
  label: string,
  format: (value: number) => string = String,
): TableColumnDef<Row> => ({
  accessorKey: key,
  header: columnHeader(label),
  meta: { align: "right" },
  cell: ({ row }) => <span className="tabular-nums">{format(row.original[key] ?? 0)}</span>,
  enableSorting: true,
});

function ReachedCell(props: { reached: boolean | null | undefined }) {
  const L = useLocalization();
  if (props.reached == null) return <>—</>;
  return <StatusBadge status={props.reached ? "success" : "error"}>{L(props.reached ? "Table:Yes" : "Table:No")}</StatusBadge>;
}

const reachedColumn = (key: "valid1Reached" | "valid2Reached", label: string): TableColumnDef<Row> => ({
  accessorKey: key,
  header: columnHeader(label),
  cell: ({ row }) => <ReachedCell reached={row.original[key]} />,
  enableSorting: true,
});

/** 预计月底与趋势是推测，列头写明推测口径。 */
function GuessHeader(props: { label: string }) {
  const L = useLocalization();
  return (
    <span title={L("App::OvertimeMachine:TrendHint")} className="cursor-help underline decoration-dotted underline-offset-4">
      {L(props.label)}
    </span>
  );
}

function TrendCell(props: { trend: boolean | null | undefined }) {
  const L = useLocalization();
  const text = trendText(props.trend, {
    reached: L("App::OvertimeMachine:TrendReached"),
    missed: L("App::OvertimeMachine:TrendMissed"),
  });
  if (props.trend == null) return <>{text}</>;
  return <StatusBadge status={props.trend ? "success" : "warning"}>{text}</StatusBadge>;
}

/** 有可比的目标时才有的列。 */
const TARGET_COLUMNS: TableColumnDef<Row>[] = [
  {
    accessorKey: "targetHours",
    header: columnHeader("App::OvertimeMachine:TargetHours"),
    meta: { align: "right" },
    cell: ({ row }) => (
      <span className="tabular-nums">{row.original.targetHours == null ? "—" : row.original.targetHours.toFixed(2)}</span>
    ),
    enableSorting: true,
  },
  reachedColumn("valid1Reached", "App::OvertimeMachine:Valid1Reached"),
  reachedColumn("valid2Reached", "App::OvertimeMachine:Valid2Reached"),
  {
    accessorKey: "projectedMinutes",
    header: () => <GuessHeader label="App::OvertimeMachine:ProjectedHours" />,
    meta: { align: "right" },
    cell: ({ row }) => <span className="tabular-nums">{projectedHours(row.original.projectedMinutes)}</span>,
    enableSorting: true,
  },
  {
    accessorKey: "trendReached",
    header: () => <GuessHeader label="App::OvertimeMachine:Trend" />,
    cell: ({ row }) => <TrendCell trend={row.original.trendReached} />,
    enableSorting: true,
  },
];

/** 列 id 就是发给后端的排序字段名。 */
const BASE_COLUMNS: TableColumnDef<Row>[] = [
  {
    accessorKey: "name",
    header: columnHeader("App::SummaryEmployee"),
    cell: ({ row }) => <EmployeeCell row={row.original} />,
    enableSorting: true,
  },
  col.text("departmentName", "App::SummaryDepartment", { enableSorting: true }),
  col.text("attendanceGroupName", "App::SummaryAttendanceGroup", { enableSorting: true }),
  numberColumn("overtimeDays", "App::OvertimeMachine:OvertimeDays"),
  numberColumn("thresholdTotalMinutes", "App::OvertimeMachine:Valid1Hours", hours),
  numberColumn("totalMinutes", "App::OvertimeMachine:Valid2Hours", hours),
  numberColumn("workdayMinutes", "App::OvertimeMachine:WorkdayHours", hours),
  numberColumn("restDayMinutes", "App::OvertimeMachine:RestDayHours", hours),
  numberColumn("issueDays", "App::OvertimeMachine:IssueDays"),
  numberColumn("noRuleDays", "App::OvertimeMachine:NoRuleDays"),
];

/** 达标列紧跟有效时长，照 HR 表的顺序。 */
const TARGET_AT = BASE_COLUMNS.findIndex((column) => "accessorKey" in column && column.accessorKey === "workdayMinutes");
const COLUMNS_WITH_TARGET = [
  ...BASE_COLUMNS.slice(0, TARGET_AT),
  ...TARGET_COLUMNS,
  ...BASE_COLUMNS.slice(TARGET_AT),
];

const QUERY = {
  defaults: {
    DepartmentId: "",
    AttendanceGroupId: "",
    HasIssue: "",
    Valid1Reached: "",
    Valid2Reached: "",
    TrendReached: "",
    Valid1HoursBelow: null as number | null,
    Valid2HoursBelow: null as number | null,
  },
};

/** 部门与考勤组下拉取自弹性时长自己的选项接口：BP 没有部门、考勤组的查看权限。 */
function useMachineOptions(): { departments: LookupOption[]; groups: LookupOption[] } {
  const { data } = useGetApiAttendanceOvertimeMachineOptions();
  return useMemo(
    () => ({
      departments: toOptions(data?.departments, (item) => item.name),
      groups: toOptions(data?.attendanceGroups, (item) => item.name),
    }),
    [data],
  );
}

export function OvertimeMachineStats(props: {
  range: Range;
  /** 看不到起算规则页签的人不传。 */
  onOpenRules?: () => void;
}) {
  const L = useLocalization();
  const { from, to } = props.range;
  const { departments: departmentOptions, groups: groupOptions } = useMachineOptions();
  const rules = useGetApiAttendanceOvertimeMachineRules();
  const noRules = rules.isSuccess && (rules.data.items ?? []).length === 0;

  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  const toggle = useCallback(
    (id: string) =>
      setOpen((current) => {
        const next = new Set(current);
        if (!next.delete(id)) next.add(id);
        return next;
      }),
    [],
  );
  const openRows = useMemo(() => ({ open, toggle }), [open, toggle]);

  // 目标是整月值，区间跨月没有可比的目标
  const target = useGetApiAttendanceOvertimeMachineTarget();
  const hasTarget = target.data?.hours != null && from.slice(0, 7) === to.slice(0, 7);
  const service = useMemo(
    () =>
      createCrudService({
        useList: createListHook({ from, to }, hasTarget),
        listKey: () => getGetApiAttendanceOvertimeMachineQueryKey(),
        policy: AttendancePermissions.FlexibleHours.Default,
        supportsFilter: true,
      }),
    [from, to, hasTarget],
  );
  const t = useAbpTable(service, {
    defaultPageSize: 50,
    columns: hasTarget ? COLUMNS_WITH_TARGET : BASE_COLUMNS,
    query: QUERY,
  });
  const { resetPaging } = t.state;
  useEffect(() => resetPaging(), [from, to, resetPaging]);

  // 与表格同一个查询，合计直接用它的缓存
  const currentParams = () => toParams(t.getListParams(), { from, to }, hasTarget);
  const list = useGetApiAttendanceOvertimeMachine(currentParams(), PREVIOUS);
  const totals = list.data?.totals;

  const yesNo = [
    { value: "", label: L("App::All") },
    { value: "1", label: L("Table:Yes") },
    { value: "0", label: L("Table:No") },
  ];
  const trendOptions = [
    { value: "", label: L("App::All") },
    { value: "1", label: L("App::OvertimeMachine:TrendReached") },
    { value: "0", label: L("App::OvertimeMachine:TrendMissed") },
  ];

  const renderDetail = (row: Row) =>
    row.employeeId && open.has(row.employeeId) ? <DayDetail employeeId={row.employeeId} from={from} to={to} /> : null;

  return (
    <OpenRowsContext.Provider value={openRows}>
      <div className="space-y-3">
        {noRules ? <NoRulesAlert onOpenRules={props.onOpenRules} /> : null}
        {list.isError ? (
          <LoadFailed
            text={L("App::OvertimeMachine:LoadFailed")}
            busy={list.isFetching}
            onRetry={() => void list.refetch()}
          />
        ) : totals ? (
          <dl className="flex flex-wrap gap-x-6 gap-y-1 rounded-xl border bg-card px-4 py-3 text-sm">
            <Total label={L("App::OvertimeMachine:TotalsLabel")} value={L("App::OvertimeMachine:People", totals.people ?? 0)} />
            <Total label={L("App::OvertimeMachine:WorkdayHours")} value={hours(totals.workdayMinutes ?? 0)} />
            <Total label={L("App::OvertimeMachine:RestDayHours")} value={hours(totals.restDayMinutes ?? 0)} />
            <Total label={L("App::OvertimeMachine:Valid1Hours")} value={hours(totals.thresholdTotalMinutes ?? 0)} />
            <Total label={L("App::OvertimeMachine:Valid2Hours")} value={hours(totals.totalMinutes ?? 0)} />
            {totals.valid1MissedPeople == null ? null : (
              <Total
                label={L("App::OvertimeMachine:Valid1Missed")}
                value={L("App::OvertimeMachine:People", totals.valid1MissedPeople)}
              />
            )}
            {totals.valid2MissedPeople == null ? null : (
              <Total
                label={L("App::OvertimeMachine:Valid2Missed")}
                value={L("App::OvertimeMachine:People", totals.valid2MissedPeople)}
              />
            )}
            {totals.trendMissedPeople == null ? null : (
              <Total
                label={L("App::OvertimeMachine:TrendMissed")}
                value={L("App::OvertimeMachine:People", totals.trendMissedPeople)}
                hint={L("App::OvertimeMachine:TrendHint")}
              />
            )}
            <Total label={L("App::OvertimeMachine:IssueDays")} value={L("App::OvertimeMachine:Days", totals.issueDays ?? 0)} />
          </dl>
        ) : null}
        {/* 悬停提示在触屏上看不到，做了推测时要在页面上写明；弹性卡靠手工导入，截止日可能早于昨天 */}
        {totals?.projectionAsOf == null ? null : (
          <p className="text-xs text-muted-foreground">{L("App::OvertimeMachine:TrendNote", totals.projectionAsOf)}</p>
        )}
        <t.Table
          renderDetail={renderDetail}
          empty={L(noRules ? "App::OvertimeMachine:EmptyNoRules" : "App::OvertimeMachine:Empty")}
        >
          <t.QueryForm>
            <t.queryForm.AppField name="DepartmentId">
              {(field) => (
                <field.ComboboxField
                  label={L("App::SummaryDepartment")}
                  options={departmentOptions}
                  placeholder={L("App::All")}
                />
              )}
            </t.queryForm.AppField>
            <t.queryForm.AppField name="AttendanceGroupId">
              {(field) => (
                <field.ComboboxField
                  label={L("App::SummaryAttendanceGroup")}
                  options={groupOptions}
                  placeholder={L("App::All")}
                />
              )}
            </t.queryForm.AppField>
            <t.queryForm.AppField name="HasIssue">
              {(field) => (
                <field.SelectField
                  label={L("App::OvertimeMachine:HasIssue")}
                  options={yesNo}
                />
              )}
            </t.queryForm.AppField>
            {hasTarget ? (
              <t.queryForm.AppField name="Valid1Reached">
                {(field) => <field.SelectField label={L("App::OvertimeMachine:Valid1Reached")} options={yesNo} />}
              </t.queryForm.AppField>
            ) : null}
            {hasTarget ? (
              <t.queryForm.AppField name="Valid2Reached">
                {(field) => <field.SelectField label={L("App::OvertimeMachine:Valid2Reached")} options={yesNo} />}
              </t.queryForm.AppField>
            ) : null}
            {hasTarget ? (
              <t.queryForm.AppField name="TrendReached">
                {(field) => <field.SelectField label={L("App::OvertimeMachine:Trend")} options={trendOptions} />}
              </t.queryForm.AppField>
            ) : null}
            <t.queryForm.AppField name="Valid1HoursBelow">
              {(field) => <field.NumberField label={L("App::OvertimeMachine:Valid1Below")} nullable step="any" />}
            </t.queryForm.AppField>
            <t.queryForm.AppField name="Valid2HoursBelow">
              {(field) => <field.NumberField label={L("App::OvertimeMachine:Valid2Below")} nullable step="any" />}
            </t.queryForm.AppField>
          </t.QueryForm>
          <t.Toolbar>
            <PermissionGuard policy={AttendancePermissions.FlexibleHours.Export}>
              <Button
                type="button"
                size="sm"
                variant="outline"
                onClick={() => window.location.assign(overtimeMachineExportUrl(currentParams()))}
              >
                <Download width={14} height={14} />
                {L("App::IssueExport")}
              </Button>
              <span className="text-xs text-muted-foreground">{L("App::OvertimeMachine:ExportHint")}</span>
            </PermissionGuard>
          </t.Toolbar>
        </t.Table>
      </div>
    </OpenRowsContext.Provider>
  );
}

function Total(props: { label: string; value: string; hint?: string }) {
  return (
    <div className="flex items-baseline gap-2">
      <dt
        className={props.hint ? "cursor-help text-muted-foreground underline decoration-dotted underline-offset-4" : "text-muted-foreground"}
        title={props.hint}
      >
        {props.label}
      </dt>
      <dd className="font-medium tabular-nums">{props.value}</dd>
    </div>
  );
}

function DayDetail(props: { employeeId: string; from: string; to: string }) {
  const L = useLocalization();
  const query = useGetApiAttendanceOvertimeMachineEmployeesEmployeeId(props.employeeId, {
    from: props.from,
    to: props.to,
  });
  if (query.isError) {
    return (
      <LoadFailed
        text={L("App::OvertimeMachine:DaysLoadFailed")}
        busy={query.isFetching}
        onRetry={() => void query.refetch()}
      />
    );
  }
  if (query.isPending) return <Skeleton className="h-24 w-full" />;
  const days = query.data.days ?? [];
  if (days.length === 0) return <p className="text-sm text-muted-foreground">{L("App::OvertimeMachine:EmptyDays")}</p>;
  return <MachineDayTable days={days} />;
}
