import { useLocalization } from "@jcoder-stack/abp-react/react";
import type { keepPreviousData } from "@tanstack/react-query";
import { createFileRoute, Link } from "@tanstack/react-router";
import { useMemo, useState } from "react";
import { z } from "zod";
import { useGetApiAttendancePeriodsCode } from "@/api/endpoints/period/period";
import {
  getGetApiAttendanceIssuesQueryKey,
  useGetApiAttendanceIssues,
} from "@/api/endpoints/issue/issue";
import type {
  GetApiAttendanceIssuesParams,
  JcStackAttendanceCalculationIssueDto as IssueDto,
} from "@/api/models";
import { JcStackAttendanceCalculationIssueStatus } from "@/api/models";
import { requirePermission } from "@/auth";
import { createCrudService, type ListParams } from "@/components/abp/crud/crud-service";
import { columnHeader, createAbpColumns } from "@/components/abp/table/column-presets";
import { type Status, StatusBadge } from "@/components/abp/table/status-badge";
import { useAbpTable } from "@/components/abp/table/use-abp-table";
import {
  loadEmployeeOptions,
  useAttendanceGroupOptions,
  useDepartmentOptions,
} from "@/components/attendance/lookups";
import { CELL_TRIGGER_META } from "@/components/attendance/cell-trigger";
import { Instant } from "@/components/attendance/tenant-time-zone";
import { toDateInput } from "@/components/attendance/time";
import { useDurationFormat } from "@/components/attendance/time-format";
import type { TableColumnDef } from "@/components/data-table/table-core";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { cn } from "@/lib/utils";
import { AttendancePermissions } from "@/permissions";
import { issueReviewState } from "@/components/attendance/confirm-review";
import { issueFlagKeys } from "@/routes/_layout/_authed/periods/-employee-days";
import {
  EmployeeIssueTable,
  IssueExportButton,
  type IssueInitialFilters,
  IssueTypesField,
  MultiFilterField,
  toIdList,
  toIssueTypes,
} from "@/routes/_layout/_authed/periods/$code/-employee-issue-table";
import { clampIssueRange } from "@/routes/_layout/_authed/periods/$code/-issue-range";
import { EmployeePeriodLink } from "@/routes/_layout/_authed/periods/-employee-period-popup";

/** 从工作台异常趋势「按人核对这天」跳来时带上那一天与所选类型（逗号分隔的 IssueFlags 位），作为筛选的初值。 */
const searchSchema = z.object({
  from: z.iso.date().optional().catch(undefined),
  to: z.iso.date().optional().catch(undefined),
  types: z.string().regex(/^\d+(,\d+)*$/).optional().catch(undefined),
});

export const Route = createFileRoute("/_layout/_authed/periods/$code/issues")({
  validateSearch: searchSchema,
  // 页面还要读周期 DTO 拿区间，PeriodAppService 是 Periods 策略——只有 Calculation 权限的账号会卡在 403 上
  beforeLoad: requirePermission([
    AttendancePermissions.Calculation.Default,
    AttendancePermissions.Periods.Default,
  ]),
  component: IssuesPage,
});

/** 照 src/api/models/jcStackAttendanceCalculationIssueStatus.ts 的成员：0 可补卡、1 已过期。
 *  可补卡是待办、已过期只剩记录价值，所以前者给 warning、后者给 neutral。 */
const ISSUE_STATUS_KEYS: Record<number, string> = {
  0: "App::IssueStatus:Open",
  1: "App::IssueStatus:Expired",
};

const ISSUE_STATUS_TONE: Record<number, Status> = {
  0: "warning",
  1: "neutral",
};

const ISSUE_STATUS_VALUES = Object.values(JcStackAttendanceCalculationIssueStatus);

/** DTO 没有 `id`（一行是某人某天的核算异常，主键是 `attendanceDayId`），
 *  补一个永不赋值的可选 `id` 满足 `createCrudService` 的行类型。 */
type IssueRow = IssueDto & { id?: string };

/** 查询表单的值全是字符串，端点参数各有类型；逐字段收窄而不是整体 cast。
 *  `Status` 与 `IncludeSubDepartments` 都用三态字符串：`pruneEmpty` 只剔 `""`/`undefined`，
 *  写成数字或布尔的默认值会让筛选计数在默认态就显示 1。 */
function toIssueParams(params: ListParams): GetApiAttendanceIssuesParams {
  return {
    EmployeeId: params.EmployeeId ? String(params.EmployeeId) : undefined,
    Filter: params.Filter ? String(params.Filter) : undefined,
    DepartmentIds: toIdList(params.DepartmentIds),
    AttendanceGroupIds: toIdList(params.AttendanceGroupIds),
    IncludeSubDepartments: params.IncludeSubDepartments !== "0",
    // 三态：留空不筛，"1" 只看已复核，"0" 只看未复核。写成布尔默认值会让筛选计数在默认态就显示 1。
    Reviewed: params.Reviewed === "" || params.Reviewed === undefined ? undefined : params.Reviewed === "1",
    Status: ISSUE_STATUS_VALUES.find((value) => String(value) === params.Status),
    IssueTypes: toIssueTypes(params.IssueTypes),
    Sorting: params.Sorting,
    SkipCount: params.SkipCount,
    MaxResultCount: params.MaxResultCount,
  };
}

/** 端点按日期区间查而不认周期号，区间得先从周期 DTO 拿（同一 query key，命中工作台的缓存）。
 *  区间未知时必须让查询挂起：`From`/`To` 缺省会被后端当成全量，一眼看去像是本周期的异常。 */
function createIssueListHook(code: string) {
  return function useIssueList(
    params: ListParams,
    options?: { query?: { placeholderData?: typeof keepPreviousData } },
  ) {
    const period = useGetApiAttendancePeriodsCode(code);
    const { from, to } = clampIssueRange(toDateInput(period.data?.dateFrom), toDateInput(period.data?.dateTo), params);
    const query = useGetApiAttendanceIssues(
      { ...toIssueParams(params), From: from, To: to },
      {
        query: {
          enabled: Boolean(from && to),
          placeholderData: options?.query?.placeholderData,
        },
      },
    );
    return {
      ...query,
      isPending: period.isPending || query.isPending,
      isFetching: period.isFetching || query.isFetching,
      isError: period.isError || query.isError,
      data: { items: query.data?.items ?? [], totalCount: query.data?.totalCount ?? 0 },
    };
  };
}

/** 姓名是看逐日的入口：核算异常看到哪天不对，弹层里看这个月每天怎么算的，筛选不丢。 */
function EmployeeCell(props: { employeeId: string | undefined; name: string | null | undefined }) {
  const { employeeId, name } = props;
  // 列定义要留在模块级（引用稳定），路径参数取不到，由单元格自己向路由要。
  const { code } = Route.useParams();
  if (!employeeId) return <span>{name}</span>;
  return (
    <EmployeePeriodLink code={code} employeeId={employeeId} name={name} fill>
      {name}
    </EmployeePeriodLink>
  );
}

/** 当日详情入口：带着日期打开这个人的逐日弹层，直接展开那天的当日详情抽屉。 */
function ReviewCell(props: { employeeId: string | undefined; date: string | undefined }) {
  const L = useLocalization();
  const { code } = Route.useParams();
  if (!props.employeeId) return null;
  return (
    <EmployeePeriodLink
      code={code}
      employeeId={props.employeeId}
      date={toDateInput(props.date)}
      className="text-sm"
    >
      {L("App::DayDetails")}
    </EmployeePeriodLink>
  );
}

/** 三态：已纠正改过数字，已确认只留了复核记录；两者都算已复核，但 HR 要分得清。 */
const REVIEW_STATE_BADGE = {
  none: { status: "neutral", key: "App::IssueReviewedNo" },
  corrected: { status: "success", key: "App::DayCorrected" },
  confirmed: { status: "info", key: "App::DayConfirmed" },
} as const;

function ReviewedCell(props: { reviewKind: number | undefined }) {
  const L = useLocalization();
  const badge = REVIEW_STATE_BADGE[issueReviewState(props.reviewKind)];
  return <StatusBadge status={badge.status}>{L(badge.key)}</StatusBadge>;
}

function FlagsCell(props: { flags: number | undefined }) {
  const L = useLocalization();
  const keys = issueFlagKeys(props.flags);
  return (
    <div className="flex flex-wrap gap-1">
      {keys.map((key) => (
        <StatusBadge key={key} status="warning">
          {L(key)}
        </StatusBadge>
      ))}
    </div>
  );
}

/** 列定义要留在模块级（引用稳定），hook 取不到，由单元格自己取。 */
function MinutesCell(props: { minutes: number | null | undefined }) {
  const formatDuration = useDurationFormat();
  return (
    <span className={cn(props.minutes ? undefined : "text-muted-foreground")}>
      {formatDuration(props.minutes)}
    </span>
  );
}

function StatusCell(props: { status: number | undefined }) {
  const L = useLocalization();
  if (props.status === undefined) return null;
  const key = ISSUE_STATUS_KEYS[props.status];
  return (
    <StatusBadge status={ISSUE_STATUS_TONE[props.status] ?? "neutral"}>
      {key ? L(key) : props.status}
    </StatusBadge>
  );
}

const col = createAbpColumns<IssueRow>();

/** 分钟数不在后端的排序白名单里：开了箭头点下去只会静默落回默认序。 */
const minutesColumn = (
  key: "absentMinutes" | "lateMinutes" | "earlyLeaveMinutes",
  label: string,
): TableColumnDef<IssueRow> => ({
  accessorKey: key,
  header: columnHeader(label),
  meta: { align: "right" },
  cell: ({ row }) => <MinutesCell minutes={row.original[key]} />,
  enableSorting: false,
});

/** 部门与考勤组取的是这一天日结果行上的值，不是「这个月属于哪个组」——一行就是一天，
 *  中途换组的人每天各归各的组。列 id 即发给后端的排序字段名。 */
const columns: TableColumnDef<IssueRow>[] = [
  {
    // accessorKey 而非 display：TanStack 的 getCanSort 要求列上有 accessorFn，display 列挂
    // enableSorting 也排不了序。列 id 即 accessorKey，正是发给后端的 Sorting 字段名
    accessorKey: "employeeName",
    header: columnHeader("App::SummaryEmployee"),
    meta: CELL_TRIGGER_META,
    cell: ({ row }) => (
      <EmployeeCell employeeId={row.original.employeeId} name={row.original.employeeName} />
    ),
    enableSorting: true,
  },
  col.text("weComAccount", "App::WeComAccount", { enableSorting: false }),
  col.text("departmentName", "App::SummaryDepartment", { enableSorting: true }),
  col.text("attendanceGroupName", "App::SummaryAttendanceGroup", { enableSorting: true }),
  col.text("date", "App::DayDate", {
    enableSorting: true,
    cell: ({ row }) => (
      <span className="whitespace-nowrap tabular-nums">{toDateInput(row.original.date)}</span>
    ),
  }),
  col.display({
    id: "issueFlags",
    header: columnHeader("App::DayIssues"),
    cell: ({ row }) => <FlagsCell flags={row.original.issueFlags} />,
  }),
  minutesColumn("absentMinutes", "App::IssueAbsentMinutes"),
  minutesColumn("lateMinutes", "App::IssueLateMinutes"),
  minutesColumn("earlyLeaveMinutes", "App::IssueEarlyLeaveMinutes"),
  col.display({
    id: "makeupDeadlineUtc",
    header: columnHeader("App::IssueMakeupDeadline"),
    cell: ({ row }) => <Instant className="whitespace-nowrap" value={row.original.makeupDeadlineUtc} empty="—" />,
  }),
  col.display({
    id: "status",
    header: columnHeader("App::IssueStatus"),
    cell: ({ row }) => <StatusCell status={row.original.status} />,
  }),
  col.display({
    id: "reviewed",
    header: columnHeader("App::IssueReviewed"),
    cell: ({ row }) => <ReviewedCell reviewKind={row.original.reviewKind} />,
  }),
  col.display({
    id: "review",
    header: columnHeader("App::DayDetails"),
    cell: ({ row }) => (
      <ReviewCell employeeId={row.original.employeeId} date={row.original.date} />
    ),
  }),
];

function ByDayTable(props: { code: string; initialFilters?: IssueInitialFilters }) {
  const L = useLocalization();
  const departmentOptions = useDepartmentOptions();
  const attendanceGroupOptions = useAttendanceGroupOptions();

  const service = useMemo(
    () =>
      createCrudService({
        useList: createIssueListHook(props.code),
        listKey: () => getGetApiAttendanceIssuesQueryKey(),
        policy: AttendancePermissions.Calculation.Default,
        supportsFilter: true,
      }),
    [props.code],
  );

  const t = useAbpTable(service, {
    // 一个周期几百个异常日，默认 10 行要翻二三十页
    defaultPageSize: 50,
    columns,
    query: {
      defaults: {
        From: props.initialFilters?.From ?? "",
        To: props.initialFilters?.To ?? "",
        IssueTypes: props.initialFilters?.IssueTypes ?? "",
        Status: "",
        Reviewed: "",
        DepartmentIds: "",
        IncludeSubDepartments: "",
        AttendanceGroupIds: "",
        EmployeeId: "",
      },
    },
  });

  return (
    <t.Table empty={L("App::IssueEmpty")}>
      <t.QueryForm>
        <t.queryForm.AppField name="From">
          {(field) => <field.DateField label={L("App::DateFrom")} />}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="To">
          {(field) => <field.DateField label={L("App::DateTo")} />}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="IssueTypes">
          {(field) => (
            <IssueTypesField value={field.state.value} onChange={field.handleChange} />
          )}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="Status">
          {(field) => (
            <field.SelectField
              label={L("App::IssueStatus")}
              options={[
                { value: "", label: L("App::IssueStatusAll") },
                { value: "0", label: L("App::IssueStatus:Open") },
                { value: "1", label: L("App::IssueStatus:Expired") },
              ]}
            />
          )}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="Reviewed">
          {(field) => (
            <field.SelectField
              label={L("App::IssueReviewed")}
              options={[
                { value: "", label: L("App::IssueReviewedAll") },
                { value: "0", label: L("App::IssueReviewedNo") },
                { value: "1", label: L("App::IssueReviewedYes") },
              ]}
            />
          )}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="DepartmentIds">
          {(field) => (
            <MultiFilterField
              label={L("App::SummaryDepartment")}
              options={departmentOptions}
              value={field.state.value}
              onChange={field.handleChange}
            />
          )}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="IncludeSubDepartments">
          {(field) => (
            <field.SelectField
              label={L("App::SummaryDepartmentScope")}
              options={[
                { value: "", label: L("App::SummaryIncludeSubDepartments") },
                { value: "0", label: L("App::SummaryOnlyThisDepartment") },
              ]}
            />
          )}
        </t.queryForm.AppField>

        <t.queryForm.AppField name="AttendanceGroupIds">
          {(field) => (
            <MultiFilterField
              label={L("App::AssignmentGroup")}
              options={attendanceGroupOptions}
              value={field.state.value}
              onChange={field.handleChange}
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
      </t.QueryForm>

      <t.Toolbar>
        <IssueExportButton code={props.code} filters={t.getListParams()} />
      </t.Toolbar>
    </t.Table>
  );
}

function IssuesPage() {
  const L = useLocalization();
  const { code } = Route.useParams();
  // 默认按人：HR 点进来是要逐人复核，按日排的流水里同一个人会散在几十页中数不清剩几个。
  // 按日视图留给「某天全厂都异常」的排查。
  const [view, setView] = useState<"employee" | "day">("employee");
  const search = Route.useSearch();
  const initialFilters = useMemo(
    () => ({ From: search.from ?? "", To: search.to ?? "", IssueTypes: search.types ?? "" }),
    [search.from, search.to, search.types],
  );

  return (
    <section className="space-y-4">
      <div className="flex items-start justify-between gap-4">
        <div>
          <h1 className="text-2xl font-normal">{L("App::Issues")}</h1>
          <p className="text-sm text-muted-foreground tabular-nums">{code}</p>
        </div>
        <div className="flex items-center gap-4">
          <ToggleGroup
            type="single"
            variant="outline"
            size="sm"
            value={view}
            // Radix 在再次点击当前项时发空串，那不是一个视图，忽略掉以免两个视图都不渲染。
            onValueChange={(value) => {
              if (value === "employee" || value === "day") setView(value);
            }}
          >
            <ToggleGroupItem value="employee">{L("App::IssuesViewByEmployee")}</ToggleGroupItem>
            <ToggleGroupItem value="day">{L("App::IssuesViewByDay")}</ToggleGroupItem>
          </ToggleGroup>
          <Link
            to="/periods/$code"
            params={{ code }}
            className="text-sm text-muted-foreground underline-offset-4 hover:underline"
          >
            {L("App::BackToWorkbench")}
          </Link>
        </div>
      </div>

      {view === "employee" ? (
        <EmployeeIssueTable code={code} exportable initialFilters={initialFilters} />
      ) : (
        <ByDayTable code={code} initialFilters={initialFilters} />
      )}
    </section>
  );
}
